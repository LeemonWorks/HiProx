using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession : IAsyncDisposable
{
    private static readonly HashSet<string> HomeWidgets = new(StringComparer.Ordinal)
    {
        "route", "sites", "mode", "health", "traffic", "events", "usage", "apps"
    };
    private sealed record Line(string Id, string Name, string Type, Dictionary<string, object> Config, string SourceKey, string Alias = "")
    {
        public string Region { get; } = RegionOf(Name);
        public bool IsNotice { get; } = System.Text.RegularExpressions.Regex.IsMatch(Name, "流量|重置|到期|更新订阅|剩余|过期|官网");
        public string Identity { get; } = NodeSignature(Type, Config);
    }
    private readonly string executable;
    private readonly Uri target;
    private readonly Uri? downloadFixture;
    private readonly IProfileStore? profileStore;
    private readonly Func<int, HttpMessageHandler>? subscriptionTransport;
    private readonly bool allowMaintenance;
    private readonly ISystemProxy? systemProxy;
    private bool ownedSystemProxy, proxyRestorePending;
    internal bool SafeStart { get; set; }
    internal bool ResumeProxy { get; init; }
    internal bool ResumeTun { get; init; }
    private readonly SemaphoreSlim commands = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object sync = new();
    private CoreProcess? core;
    private Line[] currentLines = [];
    private Dictionary<string, Line> lineIndex = new();
    private Line[] lines
    {
        get => currentLines;
        set { lineIndex = value.ToDictionary(l => l.Id); currentLines = value; }
    }
    private Task? running;
    private CancellationTokenSource? speedStop;
    private string layout = "list";
    private string theme = "system";
    private string language = "zh";
    private string homeLayout = "route sites mode health";
    private string? active;
    private string? pinned;
    private int generation = 1;
    private bool importing;
    private volatile bool disposed;
    private bool shutdownComplete;
    private readonly HashSet<string> favorites = new();
    private readonly Dictionary<string, int?> delays = new();
    public event Action<string>? Message;
    public event Action<string>? CopyRequested;
    internal CoreProcess? CurrentCore => core;
    public int? CoreProcessId { get { lock (sync) return core?.ProcessId; } }

    public DesktopSession(string executable, Uri? target = null, IProfileStore? profileStore = null,
        Func<int, HttpMessageHandler>? subscriptionTransport = null, Uri? downloadFixture = null,
        ISystemProxy? systemProxy = null)
    {
        this.executable = executable;
        this.profileStore = profileStore;
        this.subscriptionTransport = subscriptionTransport;
        this.downloadFixture = downloadFixture;
        this.systemProxy = systemProxy;
        allowMaintenance = target is null;
        this.target = target ?? new Uri("https://www.gstatic.com/generate_204");
    }

    public async Task HandleAsync(string json)
    {
        if (disposed) return;
        if (json.Length > 8_200_000) { Publish("输入超过 8 MB，请分批导入。"); return; }
        using var document = JsonDocument.Parse(json);
        var message = document.RootElement;
        if (message.ValueKind != JsonValueKind.Object) return;
        if (String(message, "op") == "vaultCancel" && Int(message, "generation") == generation)
        {
            await VaultCommandAsync("vaultCancel", message).ConfigureAwait(false);
            return;
        }
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            var op = String(message, "op");
            if (op is not ("ready" or "forgetImport" or "removeAnswer" or "monitorView") && Int(message, "generation") != generation)
            {
                if (op == "commitImport") IntakeError(message, "配置已变化，请重新预览。");
                return;
            }

            if (CanRetryProfileKeychain?.Invoke() == true && UsesProtectedProfile(op, message))
            {
                var restoringProfile = profileKeychainBlocked;
                try { await EnsureProfileKeychainAsync().ConfigureAwait(false); }
                catch (IOException error)
                {
                    ReportProfileKeychainError(op, message, error is ProfileKeychainException
                        ? "此操作需要钥匙串密钥来解密已有订阅和配置。原数据已保留，再执行此操作时可授权。"
                        : error.Message);
                    return;
                }
                if (restoringProfile && op is "settings" or "desktop" or "strategySave" or "routing" or "filters" or "saveRules" or "siteSettings" or "smartDns")
                {
                    ReportProfileKeychainError(op, message, "已读取本机配置，请核对当前设置后再保存。");
                    return;
                }
            }

            switch (op)
            {
                case "ready":
                    var initial = !profileRestored;
                    await RestoreProfileAsync().ConfigureAwait(false);
                    if (initial) { LoadAutoBudget(); LoadQuality(); }
                    if (initial && !SafeStart && allowMaintenance && (connectOnStart || ResumeProxy) &&
                        !ownedSystemProxy && !proxyRestorePending && core is not null && active is not null &&
                        (await ProbeRouteAsync(core, active, lifetime.Token).ConfigureAwait(false)).LastMs > 0)
                        await ToggleSystemProxyAsync().ConfigureAwait(false);
                    if (initial && !SafeStart && ResumeTun && core != null) await ToggleTunAsync(true).ConfigureAwait(false);
                    if (initial && SafeStart) Publish("安全模式已暂停自动连接，请在诊断页修复连接。");
                    else if (initial && PreviousUpdate != null) Publish(PreviousUpdate);
                    if (initial && automaticUpdates && allowMaintenance && !SafeStart)
                        await CheckMacUpdateAsync(false, lifetime.Token);
                    StartMaintenance();
                    break;
                case "toggleUpdates":
                    automaticUpdates = !automaticUpdates;
                    nextUpdate = default;
                    SaveAndPublish(rollback: () => automaticUpdates = !automaticUpdates);
                    if (automaticUpdates && !SafeStart) await CheckMacUpdateAsync(false, lifetime.Token);
                    break;
                case "appUpdateCancel":
                    updateStop?.Cancel();
                    break;
                case "appUpdateInstall":
                    await InstallUpdateAsync(message).ConfigureAwait(false);
                    break;
                case "appUpdatePick":
                    await CheckMacUpdateAsync(true, lifetime.Token).ConfigureAwait(false);
                    break;
                case "settings":
                    SaveMaintenancePreferences(message);
                    break;
                case "tun":
                    await ToggleTunAsync(Bool(message, "enable"), Bool(message, "perUse")).ConfigureAwait(false);
                    break;
                case "tunServiceRemove":
                    if (core?.TunActive == true || ownedSystemProxy || proxyRestorePending)
                    { Publish("请先关闭 TUN 并恢复系统代理，再撤销服务授权。"); break; }
                    if (!CoreProcess.SupportsTunBroker(executable)) break;
                    try
                    {
                        await CoreProcess.RemoveTunBrokerAsync(executable, lifetime.Token).ConfigureAwait(false);
                        Publish("TUN 网络服务授权已撤销。");
                    }
                    catch (IOException error) { Publish(error.Message); }
                    break;
                case "quickMain":
                    if (core != null && active != null && speedStop == null && siteStop == null)
                    {
                        var ms = (await ProbeRouteAsync(core, active, lifetime.Token).ConfigureAwait(false)).LastMs;
                        Publish(ms > 0 ? $"主线路延迟 {ms} ms" : "主线路检测失败");
                    }
                    break;
                case "power":
                    await ToggleSystemProxyAsync(allowServiceApproval: true).ConfigureAwait(false);
                    break;
                case "routing":
                case "filters":
                    await TrafficCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "global":
                case "rulePreview":
                case "saveRules":
                case "remoteRules":
                    await RuleCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "mainExit":
                case "mainPeriod":
                case "monitor":
                case "clearHistory":
                case "udp":
                case "stability":
                case "lookupExit":
                    await ExitCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "smartDns":
                case "dns":
                case "networkAudit":
                case "diagnose":
                    await DiagnosticCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "siteSettings":
                case "testSites":
                case "siteDirect":
                case "siteCompare":
                case "siteCancel":
                    SiteCommand(op, message);
                    break;
                case "localPortSave":
                case "localPortCheck":
                case "localPortCopy":
                    await LocalPortAsync(op, message).ConfigureAwait(false);
                    break;
                case "toolCheck":
                case "exportReport":
                case "repairNetwork":
                    await NetworkToolsAsync(op, message).ConfigureAwait(false);
                    break;
                case "strategyStatus":
                case "strategySave":
                    await StrategyCommandAsync(message, op == "strategySave").ConfigureAwait(false);
                    break;
                case "previewImport":
                    await PreviewAsync(message).ConfigureAwait(false);
                    break;
                case "commitImport":
                    await CommitAsync(message).ConfigureAwait(false);
                    break;
                case "forgetImport":
                    pending = null;
                    break;
                case "update":
                case "updateOne":
                    await PreviewUpdateAsync(message, op == "updateOne").ConfigureAwait(false);
                    break;
                case "subscriptionRequest":
                case "saveSubscriptionRequest":
                    SubscriptionSettings(message, op == "saveSubscriptionRequest");
                    break;
                case "remark":
                    ChangeSourceRemark(message);
                    break;
                case "nodeRemark":
                case "nodeEdit":
                case "nodeShare":
                case "nodeCopy":
                case "nodeDelete":
                    await NodeCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "share":
                    ShareSubscription(message);
                    break;
                case "remove":
                    OfferRemoval(message);
                    break;
                case "removeAnswer":
                    await ConfirmRemovalAsync(message).ConfigureAwait(false);
                    break;
                case "compact":
                    var oldLayout = layout;
                    var view = String(message, "view");
                    if (view is "list" or "dense" or "cards") layout = view;
                    SaveAndPublish(rollback: () => layout = oldLayout);
                    break;
                case "desktop":
                    SaveDesktop(message);
                    break;
                case "manual":
                case "pin":
                    await SwitchAsync(String(message, "id"), String(message, "op") == "pin").ConfigureAwait(false);
                    break;
                case "auto":
                    var oldPin = pinned;
                    selectorUncertain = true;
                    routePolicy.ResetImprovement();
                    pinned = null;
                    SaveAndPublish("已解除主线固定。", () => pinned = oldPin);
                    break;
                case "backup":
                case "backup2":
                case "clearBackup":
                case "clearSecond":
                    await ChangeBackupAsync(message, op).ConfigureAwait(false);
                    break;
                case "favorite":
                    lock (sync)
                    {
                        var id = String(message, "id");
                        if (id is not null && lines.Any(line => line.Id == id))
                        {
                            var added = favorites.Add(id);
                            if (!added) favorites.Remove(id);
                            SaveAndPublish(rollback: () =>
                            {
                                if (added) favorites.Remove(id);
                                else favorites.Add(id);
                            });
                        }
                    }
                    break;
                case "rescan":
                    if (!scanning) scanJob = RescanAsync(message.Clone());
                    break;
                case "speedQueue":
                case "benchmark":
                    if (op == "benchmark" && String(message, "mode") == "cancel") CancelSpeed();
                    else StartSpeed(message, op);
                    break;
                case "speedCancel":
                    CancelSpeed();
                    break;
                case "speedResults":
                    SendResults();
                    break;
                case "speedHistory":
                    SendHistory(message);
                    break;
                case "speedBudget":
                    UpdateSpeedBudget(message);
                    break;
                case "copyRuntimePort":
                    if (core is not null && core.ProxyPort == Int(message, "port"))
                        CopyRequested?.Invoke($"127.0.0.1:{core.ProxyPort}");
                    else Publish("代理端口已变化，请重试。");
                    break;
                case "monitorStats":
                case "monitorRule":
                case "monitorView":
                case "monitorPause":
                case "monitorClose":
                    await MonitorCommandAsync(op, message).ConfigureAwait(false);
                    break;
                case "vaultRefresh":
                    if (VaultFiles is not null)
                    {
                        try
                        {
                            VaultFiles.RetryKeychainAccess();
                            VaultOptions();
                        }
                        catch (Exception error) when (IsVaultError(error)) { }
                    }
                    Publish();
                    break;
                case string vaultOp when vaultOp.StartsWith("vault", StringComparison.Ordinal):
                    await Task.Run(() => VaultCommandAsync(vaultOp, message)).ConfigureAwait(false);
                    break;
                case "speedViewport":
                    SetSpeedViewport(message);
                    break;
                case "error":
                    break;
                default:
                    Publish("此操作尚未接入第一阶段开发版。");
                    break;
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        { Publish(error is IOException ? error.Message : "本次操作未完成，请检查网络与系统授权。"); }
        finally { commands.Release(); }
    }

    private async Task SwitchAsync(string? id, bool pin)
    {
        if (id is null || excluded.Contains(id) || !lines.Any(line => line.Id == id && !line.IsNotice &&
            (!traffic.Strict || traffic.Region.Length == 0 || line.Region == traffic.Region)) || core is not { } current)
        {
            Publish("线路尚未就绪。");
            return;
        }
        lock (sync)
        {
            if (speedStop is not null)
            {
                Publish("请先取消或完成当前测速。");
                return;
            }
        }
        try
        {
            var delay = await MeasureDelayAsync(new CoreDelayClient(current.Control, StrategyNumber("MainTimeoutSeconds") * 1000), id, lifetime.Token).ConfigureAwait(false);
            await current.SelectLineAsync(id, lifetime.Token).ConfigureAwait(false);
            active = id;
            failedPrimaries.Clear();
            failoverFrom = null;
            selectorUncertain = false;
            JournalOf(id).LastFailure = default;
            pinned = pin ? id : null;
            routePaused = false;
            routePolicy.Selected(DateTime.UtcNow, StrategyNumber("ProtectionMinutes"));
            RecordRoute(id, delay, DateTime.UtcNow);
            SaveAndPublish(pin ? "主线路已固定。" : "主线路已切换。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
        {
            selectorUncertain = true;
            Publish("线路验证或切换失败，保留当前主线路。");
        }
    }

    private readonly Queue<string> events = new();
    private bool windowHidden;
    public void SetWindowVisible(bool visible)
    {
        lock (sync)
        {
            if (disposed || windowHidden == !visible) return;
            windowHidden = !visible;
            if (!visible) { monitorEpoch++; monitorFresh = false; }
            if (visible) Publish();
        }
    }

    private JsonArray MenuLines()
    {
        var rows = new JsonArray();
        foreach (var line in lines.Where(l => !l.IsNotice && !excluded.Contains(l.Id))
            .OrderByDescending(l => l.Id == active).ThenByDescending(l => favorites.Contains(l.Id))
            .ThenByDescending(l => exitJournal.GetValueOrDefault(l.Identity)?.Score ?? routeQuality.GetValueOrDefault(l.Id)?.Score ?? 0).Take(15))
            rows.Add((JsonNode)new JsonObject { ["id"] = line.Id, ["name"] = line.Name, ["excluded"] = false,
                ["info"] = false, ["favorite"] = favorites.Contains(line.Id), ["ms"] = delays.GetValueOrDefault(line.Id) ?? 0,
                ["score"] = JsonNodes.Value(exitJournal.GetValueOrDefault(line.Identity)?.Score) });
        return rows;
    }

    private void Publish(string? notice = null)
    {
        lock (sync)
        {
            if (!string.IsNullOrWhiteSpace(notice))
            {
                events.Enqueue($"{DateTime.Now:HH:mm:ss} · {notice}");
                while (events.Count > 160) events.Dequeue();
            }
            if (!Connected) { startedCapture = default; rateDown = rateUp = 0; }
            else if (startedCapture == default) startedCapture = DateTime.UtcNow;
            if (windowHidden)
            {
                var selected = lines.FirstOrDefault(line => line.Id == active);
                Send(new JsonObject
                {
                    ["kind"] = "menuStatus", ["generation"] = generation, ["ui"] = UiPreferences(),
                    ["on"] = Connected, ["system"] = ownedSystemProxy, ["tun"] = core?.TunActive == true,
                    ["active"] = active, ["lineName"] = selected?.Name, ["global"] = routingMode == MacRuleEngine.GlobalMode,
                    ["direct"] = routingMode == MacRuleEngine.DirectMode, ["lines"] = MenuLines(), ["down"] = Rate(rateDown), ["up"] = Rate(rateUp)
                });
                return;
            }
            var state = new JsonObject
            {
                ["generation"] = generation,
                ["lineSession"] = "macos-phase1-" + generation,
                ["notice"] = notice,
                ["on"] = ownedSystemProxy || core?.TunActive == true,
                ["dead"] = core is null || core.Dead,
                ["system"] = ownedSystemProxy,
                ["tun"] = core?.TunActive == true,
                ["tunService"] = core?.TunActive == true ? "运行中" : "按需授权",
                ["tunVersionApproval"] = CoreProcess.SupportsTunBroker(executable),
                ["global"] = routingMode == MacRuleEngine.GlobalMode,
                ["direct"] = routingMode == MacRuleEngine.DirectMode,
                ["busy"] = importing,
                ["speedBusy"] = speedStop != null,
                ["checking"] = checkingDuplicates, ["scanning"] = scanning, ["remaining"] = remaining, ["testing"] = testing,
                ["changing"] = selectorUncertain || importing, ["missing1"] = missing1 != null, ["missing2"] = missing2 != null,
                ["webLine"] = RouteIdFor("claude.ai"), ["apiLine"] = RouteIdFor("api.anthropic.com"),
                ["failover"] = failoverFrom == null ? null : new JsonObject { ["from"] = failoverFrom,
                    ["at"] = failoverAt.ToLocalTime().ToString("HH:mm"), ["rounds"] = failoverRounds },
                ["active"] = active,
                ["pinned"] = pinned,
                ["googleLine"] = ServiceLine("GOOGLE", lines, excluded),
                ["aiLine"] = ServiceLine("AI", lines, excluded),
                ["networkLabel"] = networkLabel,
                ["rateDown"] = rateDown, ["rateUp"] = rateUp,
                ["down"] = Rate(rateDown), ["up"] = Rate(rateUp),
                ["seconds"] = Connected ? (int)(DateTime.UtcNow - startedCapture).TotalSeconds : 0,
                ["port"] = JsonNodes.Value(core?.ProxyPort),
                ["supportUrl"] = SupportAddress,
                ["legacyBuild"] = false, ["downloading"] = updateStop != null, ["updateVersion"] = availableVersion, ["releaseNotes"] = updateNotes,
                ["updateStatus"] = updateStatus, ["updateFailed"] = updateFailed,
                ["updateReady"] = updatePath != null, ["autoUpdates"] = automaticUpdates,
                ["runtime"] = new JsonObject
                {
                    ["os"] = "macOS " + Environment.OSVersion.Version, ["build"] = MacBuild, ["cpus"] = Environment.ProcessorCount,
                    ["core"] = "HiProx Core 1.2.2",
                    ["web"] = "WKWebView"
                },
                ["ui"] = UiPreferences(),
                ["sceneMode"] = scene, ["boot"] = LoginEnabled?.Invoke() ?? false,
                ["settings"] = new JsonObject
                {
                    ["LineView"] = layout,
                    ["Region"] = traffic.Region, ["Google"] = traffic.Google, ["AI"] = traffic.AI,
                    ["Strict"] = traffic.Strict, ["Keywords"] = traffic.Keywords,
                    ["Exclude"] = JsonNodes.FromStrings(traffic.Exclude),
                    ["Parallel"] = probeParallel,
                    ["TimeoutSeconds"] = probeTimeout,
                    ["Interval"] = probeInterval, ["Connect"] = connectOnStart,
                    ["Auto"] = autoRefresh,
                    ["NotifyExit"] = notifyExit,
                    ["WarnUsage"] = warnUsage
                },
                ["strategy"] = strategy.DeepClone(),
                ["preferred"] = preferredBackup,
                ["secondary"] = secondaryBackup,
                ["paused"] = routePaused,
                ["backups"] = JsonNodes.FromStrings(BackupOrder().Take(2)),
                ["areas"] = JsonNodes.FromStrings(lines.Select(line => line.Region).Distinct()),
                ["sources"] = SourceRows(),
                ["lines"] = LineRows(),
                ["rules"] = MacRuleEngine.Write(userRules),
                ["log"] = JsonNodes.FromStrings(events.Reverse()),
                ["remoteRuleSets"] = RemoteRuleRows(),
                ["websites"] = SiteState(),
                ["smartDns"] = DnsState(),
                ["diagnosis"] = diagnosis,
                ["toolsResult"] = toolsResult,
                ["monitor"] = MonitorState(),
                ["count"] = connectionCount,
                ["vault"] = VaultState(),
                ["speed"] = SpeedState()
            };
            WriteExitState(state);
            Send(state);
        }
    }

    private void Intake(JsonElement message, JsonObject data) =>
        Send(new JsonObject { ["kind"] = "intake", ["request"] = Int(message, "request"), ["data"] = data });

    private void Send(JsonNode message) { if (!disposed) Message?.Invoke(message.ToJsonString()); }

    private static string? String(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Int(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : -1;

    private static bool Bool(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.True;

    public async ValueTask DisposeAsync()
    {
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (shutdownComplete) return;
            if (ownedSystemProxy && systemProxy is not null)
            {
                await systemProxy.RestoreAsync().ConfigureAwait(false);
                ownedSystemProxy = false;
            }
            if (exitDirty && !disposed && !profileBlocked) FlushExits(DateTime.UtcNow);
            if (qualityWriter != null) await qualityWriter.ConfigureAwait(false);
            SaveQuality();
            if (qualityWriter != null) await qualityWriter.ConfigureAwait(false);
            disposed = true;
            lifetime.Cancel();
            if (updateJob != null) await updateJob.ConfigureAwait(false);
            if (updatePath != null) RemoveDownload(updatePath);
            if (scanJob != null) await scanJob.ConfigureAwait(false);
            if (sourceRefresh != null) await sourceRefresh.ConfigureAwait(false);
            if (resolverRefresh != null) await resolverRefresh.ConfigureAwait(false);
            if (duplicateTask != null) await duplicateTask.ConfigureAwait(false);
            if (maintenance is not null) await maintenance.ConfigureAwait(false);
            if (running is not null) await running.ConfigureAwait(false);
            if (siteJob is not null) await siteJob.ConfigureAwait(false);
            if (core is not null) await core.DisposeAsync().ConfigureAwait(false);
            lock (sync) core = null;
            lifetime.Dispose();
            shutdownComplete = true;
        }
        finally { commands.Release(); }
    }

    internal string? TunDiagnosticPath { get; init; }

    private async Task ToggleTunAsync(bool enable, bool perUse = false)
    {
        var previous = core;
        if (previous is null || active is null) { Publish("请先导入可用线路。"); return; }
        if (enable == previous.TunActive) { Publish(); return; }
        if (!OperatingSystem.IsMacOS()) { Publish("TUN 需要 macOS 网络服务。"); return; }
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或站点检测。"); return; }
        CoreProcess? candidate = null;
        CoreProcess? tracedCore = null;
        var tunTrace = enable && TunDiagnosticPath is not null ? new TunDiagnostic() : null;
        tunTrace?.Record("enable-requested", previous.ProcessId);
        var selection = routePaused ? "REJECT" : active;
        var originalPort = previous.ProxyPort;
        var fixedPort = StrategyNumber("Port");
        var targetPort = fixedPort != 0 ? fixedPort : ownedSystemProxy ? originalPort : 0;
        var portHandoffStarted = false;
        var proxyUpdateAttempted = false;
        var committed = false;
        var stage = "启动候选内核";
        string? notice = null;
        importing = true;
        Publish();
        try
        {
            var settings = CoreSettings(tun: enable);
            settings["mixed-port"] = 0;
            candidate = await CoreProcess.StartAsync(executable, lines.Select(line => line.Config).ToArray(),
                lifetime.Token, settings, prepareTun: enable, tunDiagnostic: tunTrace).ConfigureAwait(false);
            tracedCore = candidate;
            await candidate.SelectLineAsync(selection, lifetime.Token).ConfigureAwait(false);
            if (enable)
            {
                stage = "验证主线和服务线路";
                if (!await RoutesReadyAsync(candidate, lifetime.Token).ConfigureAwait(false))
                    throw new IOException("主线或服务线路验证失败，未接管网络。");
                stage = "授权并配置 TUN";
                await candidate.EnableTunAsync(executable, selection, strategy["TunStack"]!.GetValue<string>(), StrategyNumber("Mtu"), StrategyNumber("UdpTimeout"), lifetime.Token, perUse).ConfigureAwait(false);
                stage = "复核 TUN 路由";
                if (!await candidate.TunRoutesValidAsync(lifetime.Token).ConfigureAwait(false))
                    throw new IOException("TUN 网卡或系统路由与预期不符。");
                stage = "复核 TUN DNS 和连通性";
                await VerifyNetworkPathAsync(candidate, lifetime.Token).ConfigureAwait(false);
            }
            if (targetPort != 0)
            {
                stage = "交接本地代理端口";
                // Retain the system proxy endpoint without requesting authorization to rewrite it.
                if (targetPort == originalPort)
                {
                    portHandoffStarted = true;
                    await previous.ChangePortAsync(0, selection, lifetime.Token).ConfigureAwait(false);
                }
                await candidate.ChangePortAsync(targetPort, selection, lifetime.Token).ConfigureAwait(false);
                if (enable && !await candidate.TunRoutesValidAsync(lifetime.Token).ConfigureAwait(false))
                    throw new IOException("代理端口交接后，TUN 网卡或系统路由失效。");
            }
            if (ownedSystemProxy && systemProxy is not null && candidate.ProxyPort != originalPort)
            {
                stage = "更新系统代理";
                proxyUpdateAttempted = true;
                await systemProxy.SetAsync(candidate.ProxyPort).ConfigureAwait(false);
            }
            lock (sync)
            {
                core = candidate;
                candidate = null;
                generation++;
            }
            committed = true;
            notice = enable ? "TUN 虚拟网卡已开启。" : "TUN 已关闭。";
            ResetNetworkMeasurements();
            try { await previous.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) when (IsProfileError(error) || error is System.ComponentModel.Win32Exception)
            { notice += "旧内核清理失败，请在诊断页检查网络状态。"; }
        }
        catch (Exception error) when (IsTunSwitchError(error))
        {
            tunTrace?.Record("rollback-trigger", candidate?.ProcessId, stage, error);
            var reason = error switch
            {
                IOException or UnauthorizedAccessException => error.Message,
                HttpRequestException http when http.StatusCode is { } status => $"请求失败（HTTP {(int)status}）。",
                OperationCanceledException => "操作取消或超时。",
                _ => "内核或系统操作失败。"
            };
            notice = $"TUN 切换未完成（{stage}）。{reason}";
        }
        catch (Exception error)
        {
            tunTrace?.Record("enable-exception", candidate?.ProcessId, stage, error);
            throw;
        }
        finally
        {
            if (!committed)
            {
                notice ??= $"TUN 切换未完成（{stage}）。";
                var candidatePort = candidate?.ProxyPort;
                if (candidate is not null)
                {
                    try { await candidate.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception cleanup) when (IsTunSwitchError(cleanup))
                    {
                        tunTrace?.Record("candidate-cleanup-failed", error: cleanup);
                        notice += "候选内核或网卡清理失败。";
                    }
                }
                try
                {
                    using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    if (!previous.Dead && portHandoffStarted)
                        await previous.ChangePortAsync(originalPort, selection, rollback.Token, verifyUnchanged: true).ConfigureAwait(false);
                    if (!previous.Dead && proxyUpdateAttempted && candidatePort is int port && systemProxy?.Owns(port) == true)
                        await systemProxy.SetAsync(originalPort).ConfigureAwait(false);
                    notice += previous.Dead ? "原内核已停止，请在诊断页修复连接。" : "已保留原内核。";
                }
                catch (Exception rollbackError) when (IsTunSwitchError(rollbackError))
                {
                    tunTrace?.Record("previous-restore-failed", error: rollbackError);
                    notice += "原端口或系统代理未能恢复，请在诊断页修复连接。";
                }
            }
            if (tunTrace is not null)
            {
                if (tracedCore is not null) tracedCore.TunDiagnostic = null;
                tunTrace.Record(committed ? "switch-committed" : "rollback-finished", detail: notice);
                try { tunTrace.Save(TunDiagnosticPath!); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(error);
                    notice += "TUN 诊断文件未能保存。";
                }
            }
            importing = false;
            Publish(notice);
        }
    }

    private static bool IsTunSwitchError(Exception error) =>
        IsProfileError(error) || error is HttpRequestException or System.ComponentModel.Win32Exception or OperationCanceledException
            or System.Net.Sockets.SocketException;

    private async Task ToggleSystemProxyAsync(bool allowServiceApproval = false)
    {
        if (systemProxy is null) { Publish("当前宿主没有系统代理权限接口。"); return; }
        try
        {
            if (ownedSystemProxy)
            {
                await systemProxy.RestoreAsync().ConfigureAwait(false);
                ownedSystemProxy = false;
                if (!Connected && batch?.Automatic == true) CancelSpeed();
            }
            else if (core is { Dead: false } runningCore)
            {
                if (!await RoutesReadyAsync(runningCore, lifetime.Token).ConfigureAwait(false))
                { Publish("主线或服务线路尚未通过检测，未开启系统代理。"); return; }
                await systemProxy.SetAsync(runningCore.ProxyPort, allowServiceApproval).ConfigureAwait(false);
                ownedSystemProxy = true;
                proxyRestorePending = false;
            }
            else { Publish("请先导入可用线路。"); return; }
            Publish(ownedSystemProxy ? "系统代理已启用。" : "此前的系统代理设置已恢复。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Publish(error is IOException ? error.Message : "系统代理设置未能确认，请检查 macOS 授权或重试。");
        }
    }
}
