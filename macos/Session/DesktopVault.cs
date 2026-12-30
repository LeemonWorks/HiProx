using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private sealed record VaultPreview(string Token, DateTime Expires, string Basis, JsonObject Profile, string Source, JsonArray Changes);

    private sealed record VaultResult(string Request, string Status, string Message);

    private sealed record VaultPlan(Source[] Sources, Line[] Lines, string? Active, string? Pinned, List<MacUserRule> Rules,
        List<RuleSet> RuleSets, string RoutingMode, JsonObject Strategy, string? Preferred, string? Secondary,
        HashSet<string> Favorites, string Theme, string Language, string Layout, string Home, bool AutoRefresh, JsonObject Profile);

    private enum VaultKind { Bool, Number, String, Array, Object }

    private VaultSnapshots? vaultStore;
    private VaultPreview? vaultPreview;
    private VaultResult? vaultResult;
    private (int Keep, bool Automatic, bool WebDav)? vaultSettings;
    private CancellationTokenSource? vaultCancel;
    private string? vaultRunning;
    private bool vaultCanCancel;

    // Supplied by the host: MacVaultFiles in the packaged app, a temporary folder in VaultSmoke.
    public IVaultFiles? VaultFiles { get; init; }

    private JsonObject VaultState()
    {
        if (vaultPreview is { } stale && stale.Expires <= DateTime.UtcNow) vaultPreview = null;
        var keep = 10;
        var automatic = false;
        var webDav = false;
        string? warning = null;
        var snapshots = new JsonArray();
        if (VaultFiles is null) warning = "保险库文件接口未就绪";
        else
        {
            try
            {
                (keep, automatic, webDav) = VaultOptions(allowPrompt: false);
                foreach (var row in VaultStore().List())
                    snapshots.Add((JsonNode)new JsonObject
                    {
                        ["id"] = row.Id, ["time"] = JsonValue.Create(row.Time), ["kind"] = row.Kind
                    });
            }
            catch (Exception error) when (IsVaultError(error))
            {
                warning = "无法读取本机保险库设置或快照";
                snapshots = new JsonArray();
            }
        }
        var preview = vaultPreview;
        return new JsonObject
        {
            ["keep"] = keep, ["automatic"] = automatic, ["webDav"] = webDav, ["warning"] = warning, ["snapshots"] = snapshots,
            ["preview"] = preview is null ? null : new JsonObject
            {
                ["token"] = preview.Token, ["expires"] = JsonValue.Create(preview.Expires), ["source"] = preview.Source,
                ["empty"] = !(preview.Profile["sources"] is JsonArray sources && sources.Count != 0),
                ["changes"] = preview.Changes.DeepClone()
            },
            ["result"] = vaultResult is null ? null : new JsonObject
            {
                ["request"] = vaultResult.Request, ["status"] = vaultResult.Status, ["message"] = vaultResult.Message
            },
            ["running"] = vaultRunning,
            ["canCancel"] = vaultCanCancel && vaultCancel is { IsCancellationRequested: false }
        };
    }

    private async Task VaultCommandAsync(string op, JsonElement message)
    {
        if (op == "vaultCancel")
        {
            if (vaultRunning is not null && String(message, "request") == vaultRunning)
            {
                try { vaultCancel?.Cancel(); }
                catch (ObjectDisposedException) { /* The request already completed. */ }
            }
            return;
        }
        if (op is not ("vaultOptions" or "vaultSnapshot" or "vaultPreviewSnapshot" or "vaultDiscard" or "vaultRestore" or
            "vaultExport" or "vaultImport" or "vaultUpload" or "vaultDownload")) return;
        if (vaultCancel is not null) return;
        if (!message.TryGetProperty("request", out var id) || id.ValueKind != JsonValueKind.String ||
            !Guid.TryParseExact(id.GetString(), "N", out _)) return;
        var request = id.GetString()!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        vaultCancel = stop;
        vaultRunning = request;
        vaultCanCancel = op is "vaultRestore" or "vaultExport" or "vaultImport" or "vaultUpload" or "vaultDownload" or "vaultPreviewSnapshot";
        if (op is "vaultImport" or "vaultDownload" or "vaultPreviewSnapshot") vaultPreview = null;
        Publish();
        try
        {
            var done = await VaultRunAsync(op, message, stop.Token).ConfigureAwait(false);
            vaultResult = new VaultResult(request, "ok", done);
        }
        catch (OperationCanceledException)
        {
            vaultResult = new VaultResult(request, "cancelled", stop.IsCancellationRequested || op is "vaultExport" or "vaultImport"
                ? op == "vaultUpload" ? "已取消，远端写入状态可能未知" : "已取消，原配置未更改"
                : op == "vaultUpload" ? "WebDAV 超时，远端写入状态未知" : "WebDAV 下载超时，原配置未更改");
        }
        catch (VaultProblem problem) { vaultResult = new VaultResult(request, "error", problem.Message); }
        catch (CryptographicException) { vaultResult = new VaultResult(request, "error", "密码错误、备份已损坏，或该文件不是 HiProx 加密备份"); }
        catch (JsonException) { vaultResult = new VaultResult(request, "error", "备份数据格式无效"); }
        catch (HttpRequestException)
        {
            vaultResult = new VaultResult(request, "error", op == "vaultUpload" ? "WebDAV 连接失败，远端写入状态可能未知" : "WebDAV 连接失败");
        }
        catch (ProfileKeychainException)
        {
            vaultResult = new VaultResult(request, "error", "此操作需要钥匙串密钥来解密本机数据。原数据已保留，再执行此操作时可授权。");
        }
        catch (InvalidDataException invalid) { vaultResult = new VaultResult(request, "error", invalid.Message); }
        catch (IOException)
        {
            vaultResult = new VaultResult(request, "error", op == "vaultDownload" ? "未能读完 WebDAV 备份" : "无法读取或写入文件");
        }
        catch (UnauthorizedAccessException) { vaultResult = new VaultResult(request, "error", "没有读取或写入文件的权限"); }
        catch (Exception error) when (IsVaultError(error) || error is ArgumentException or OverflowException or KeyNotFoundException) { vaultResult = new VaultResult(request, "error", "保险库操作失败，原配置未更改"); }
        finally
        {
            vaultCancel = null;
            vaultRunning = null;
            vaultCanCancel = false;
            Publish();
        }
    }

    private async Task<string> VaultRunAsync(string op, JsonElement message, CancellationToken token)
    {
        switch (op)
        {
            case "vaultOptions":
            {
                var keep = Int(message, "keep");
                if (keep is < 1 or > 50) throw new VaultProblem("快照保留数量必须为 1–50");
                VaultFiles?.RetryKeychainAccess();
                VaultStore().SaveOptions(keep, Bool(message, "automatic"), Bool(message, "webDav"));
                vaultSettings = (keep, Bool(message, "automatic"), Bool(message, "webDav"));
                return VaultStore().Prune(keep) ? "已保存保险库设置" : "已保存设置，部分旧快照未能清理";
            }
            case "vaultSnapshot":
            {
                await EnsureProfileKeychainAsync().ConfigureAwait(false);
                var current = VaultCurrentProfile();
                VaultFiles?.RetryKeychainAccess();
                var id = VaultStore().Save(current, "manual");
                var clean = VaultStore().Prune(VaultOptions().Keep);
                return (clean ? "已创建手动快照：" : "部分旧快照未能清理；已创建快照：") + Path.Combine(VaultStore().Root, id);
            }
            case "vaultPreviewSnapshot":
            {
                var id = VaultText(message, "snapshot", 96);
                VaultFiles?.RetryKeychainAccess();
                var profile = await Task.Run(() => VaultStore().Read(id), token).ConfigureAwait(false);
                await EnsureProfileKeychainAsync().ConfigureAwait(false);
                vaultPreview = VaultPreviewOf(profile, "本机快照");
                return "已生成快照回滚预览";
            }
            case "vaultDiscard":
                vaultPreview = null;
                return "已取消恢复，原配置未更改";
            case "vaultRestore":
                return await VaultRestoreAsync(message, token).ConfigureAwait(false);
            case "vaultExport":
                return await VaultExportAsync(message, true, token).ConfigureAwait(false);
            case "vaultUpload":
                return await VaultExportAsync(message, false, token).ConfigureAwait(false);
            case "vaultImport":
                return await VaultImportAsync(message, true, token).ConfigureAwait(false);
            case "vaultDownload":
                return await VaultImportAsync(message, false, token).ConfigureAwait(false);
            default:
                throw new VaultProblem("未知的保险库操作");
        }
    }

    // Called by the other partial commands before they apply a change; the vault kind names match the UI list.
    private void VaultSnapshotBeforeChange(string kind, bool allowPrompt = true)
    {
        try
        {
            if (VaultFiles is not { } files) return;
            if (allowPrompt) files.RetryKeychainAccess();
            if (!VaultOptions(allowPrompt).Automatic) return;
            if (!allowPrompt && !files.CanSaveSnapshotWithoutPrompt)
                throw new IOException("保险库尚未授权保存自动快照。");
            VaultStore().Save(VaultCurrentProfile(), kind is "sources" or "rules" or "routing" or "settings" ? kind : "apply");
            VaultStore().Prune(VaultOptions().Keep);
        }
        catch (Exception error) when (IsVaultError(error)) { throw new IOException("无法创建自动快照，配置未应用。", error); }
    }

    private VaultSnapshots VaultStore() =>
        vaultStore ??= VaultFiles is { } files ? new VaultSnapshots(files) : throw new VaultProblem("保险库文件接口未就绪");

    private (int Keep, bool Automatic, bool WebDav) VaultOptions(bool allowPrompt = true)
    {
        if (vaultSettings is { } cached) return cached;
        var options = VaultStore().Options(allowPrompt);
        vaultSettings = options;
        return options;
    }

    private JsonObject VaultCurrentProfile()
    {
        if (profileStore is not { } store) throw new VaultProblem("本机配置存储未就绪");
        return store.Load() ?? new JsonObject { ["version"] = 1, ["sources"] = new JsonArray(), ["lines"] = new JsonArray() };
    }

    private string VaultBasis() => Convert.ToHexString(SHA256.HashData(VaultCodec.Serialize(VaultCurrentProfile())));

    private VaultPreview VaultPreviewOf(JsonObject profile, string source)
    {
        var plan = VaultPlanOf(profile);
        var changes = VaultDiff(VaultCurrentProfile(), plan);
        return new VaultPreview(Guid.NewGuid().ToString("N"), DateTime.UtcNow.AddMinutes(10), VaultBasis(),
            profile.DeepClone().AsObject(), source, changes);
    }

    private async Task<string> VaultRestoreAsync(JsonElement message, CancellationToken token)
    {
        var preview = vaultPreview;
        vaultPreview = null;
        if (preview is null || preview.Expires <= DateTime.UtcNow || String(message, "token") != preview.Token)
            throw new VaultProblem("预览已过期或当前配置已变化，请重新预览");
        if (speedStop is not null || siteStop is not null || core?.TunActive == true)
            throw new VaultProblem("请先结束测速、站点检测并关闭 TUN，再恢复配置。");
        if (profileStore is not { } store) throw new VaultProblem("本机配置存储未就绪");
        await EnsureProfileKeychainAsync().ConfigureAwait(false);
        if (VaultBasis() != preview.Basis) throw new VaultProblem("预览已过期或当前配置已变化，请重新预览");
        VaultFiles?.RetryKeychainAccess();
        if (preview.Profile["speed"] is JsonObject speed)
        {
            speed["autoDay"] = JsonValue.Create(autoBudgetDay);
            speed["autoUsed"] = autoUsedBytes;
        }
        var plan = VaultPlanOf(preview.Profile);
        await using var checkedSession = new DesktopSession(executable, target);
        try
        {
            checkedSession.VaultAdopt(plan);
            _ = checkedSession.CoreSettings();
        }
        catch (Exception error) when (IsVaultError(error) || error is NullReferenceException or ArgumentException or OverflowException)
        { throw new VaultProblem("备份中的运行设置无效，原配置已保留。"); }
        var previous = VaultCurrentProfile();
        CoreProcess? candidate = null;
        CoreProcess? replaced = null;
        string? recovery = null;

        try
        {
            if (plan.Active is not null && plan.Lines.Length != 0)
            {
                var settings = checkedSession.CoreSettings();
                if (core is not null && checkedSession.StrategyNumber("Port") == core.ProxyPort)
                    settings["mixed-port"] = 0;
                candidate = await CoreProcess.StartAsync(executable, plan.Lines.Select(line => line.Config).ToArray(), token,
                    settings).ConfigureAwait(false);
                await candidate.SelectLineAsync(plan.Active, token).ConfigureAwait(false);
                if ((Connected || core != null) && !await checkedSession.RoutesReadyAsync(candidate, token).ConfigureAwait(false))
                    throw new VaultProblem("备份中的主线或服务线路不可用，保留当前配置。");
            }
            token.ThrowIfCancellationRequested();
            recovery = VaultStore().Save(previous, "restore");
            try { store.Save(preview.Profile); }
            catch (Exception error) when (IsVaultError(error)) { throw new VaultProblem("无法写入本机配置，原配置未更改"); }
            if (ownedSystemProxy && systemProxy is not null)
            {
                try
                {
                    if (candidate is null) await systemProxy.RestoreAsync().ConfigureAwait(false);
                    else await systemProxy.SetAsync(candidate.ProxyPort).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    VaultRollback(store, previous);
                    throw new VaultProblem("系统代理未能切换，配置已回退为恢复前状态。");
                }
            }
            try
            {
                lock (sync)
                {
                    replaced = core;
                    VaultAdopt(plan);
                    core = candidate;
                    if (candidate is null) ownedSystemProxy = false;
                    candidate = null;
                    generation++;
                }
            }
            catch (Exception error) when (IsVaultError(error))
            {
                VaultRollback(store, previous);
                throw new VaultProblem("备份应用失败，已保留恢复前快照。");
            }

            if (replaced is not null) await replaced.DisposeAsync().ConfigureAwait(false);
            var portNotice = "";
            if (core is not null && StrategyNumber("Port") != 0 && StrategyNumber("Port") != core.ProxyPort)
            {
                try { await SetRuntimePortAsync(StrategyNumber("Port")).ConfigureAwait(false); }
                catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException)
                {
                    portNotice = $"，指定端口切换失败，当前端口为 {core.ProxyPort}，请检查代理设置";
                }
            }
            var clean = VaultStore().Prune(VaultOptions().Keep);
            var kept = recovery is null ? "" : "；变更前快照：" + Path.Combine(VaultStore().Root, recovery);
            return (clean ? "" : "部分旧快照未能清理；") + "配置已恢复" + portNotice +
                (Path.IsPathFullyQualified(preview.Source) ? "：" + preview.Source : "") + kept;
        }
        finally
        {
            if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false);

        }
    }

    private void VaultRollback(IProfileStore store, JsonObject previous)
    {
        try { store.Save(previous); }
        catch (Exception error) when (IsVaultError(error)) { throw new VaultProblem("配置回退失败，请从恢复前快照重新恢复。"); }
    }

    private void VaultAdopt(VaultPlan plan)
    {
        ruleSets.Clear();
        ruleSets.AddRange(plan.RuleSets);
        userRules = [.. plan.Rules];
        routingMode = plan.RoutingMode;
        strategy = plan.Strategy;
        preferredBackup = plan.Preferred;
        secondaryBackup = plan.Secondary;
        RestoreExits(plan.Profile["exits"] as JsonObject);
        RestorePreferences(plan.Profile);
        RestoreTraffic(plan.Profile, plan.Lines, plan.Sources);
        RestoreServiceSelections(plan.Profile);
        RestoreDiagnostics(plan.Profile);
        delays.Clear();
        lastTcp.Clear(); lastFirst.Clear(); lastDelay.Clear();
        lastReadings.Clear();
        lastDownloads.Clear();
        routeQuality.Clear();
        failedPrimaries.Clear();
        failedPrimaries.UnionWith(Strings(plan.Profile["routing"]?["failedPrimaries"]));
        routePaused = false;
        speedHistory.Clear();
        RestoreSpeed(plan.Profile["speed"], plan.Lines);
        favorites.Clear();
        foreach (var id in plan.Favorites) favorites.Add(id);
        layout = plan.Layout;
        homeLayout = plan.Home;
        theme = plan.Theme;
        language = plan.Language;
        autoRefresh = plan.AutoRefresh;
        sources = plan.Sources;
        lines = plan.Lines;
        active = plan.Active;
        pinned = plan.Pinned;
        pending = null;
        removal = null;
        sourceErrors.Clear();
        batch = null;
        lineNumber = plan.Lines
            .Select(line => int.TryParse(line.Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
            .DefaultIfEmpty().Max();
    }

    private VaultPlan VaultPlanOf(JsonObject profile)
    {
        if (profile["version"] is not JsonValue version || !version.TryGetValue<int>(out var format) || format != 1)
            throw new VaultProblem("备份不是 HiProx Mac 配置格式");
        if (profile["sources"] is not JsonArray savedSources || profile["lines"] is not JsonArray savedLines)
            throw new VaultProblem("备份缺少来源或线路列表");
        if (savedSources.Count > 3000 || savedLines.Count > 3000) throw new VaultProblem("备份中的来源或线路过多");
        var nextSources = new List<Source>();
        var nextLines = new List<Line>();
        try
        {
            foreach (var item in savedSources) nextSources.Add(ReadSource(item));
            foreach (var item in savedLines) nextLines.Add(ReadLine(item));
        }
        catch (Exception error) when (IsVaultError(error) || error is NullReferenceException)
        {
            throw new VaultProblem("备份中的来源或线路无效");
        }
        var keys = nextSources.Select(source => source.Key).ToHashSet(StringComparer.Ordinal);
        if (keys.Count != nextSources.Count || nextLines.Any(line => !keys.Contains(line.SourceKey)))
            throw new VaultProblem("备份中的来源和线路不一致");
        var ids = nextLines.Select(line => line.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != nextLines.Count) throw new VaultProblem("备份中的线路标识重复");
        if (nextSources.Any(source => source.Name.Length > 256 || source.Remark.Length > 40 || source.Usage.Length > 128 ||
            source.Agent.Length > 512 || (source.Url.Length != 0 && !ValidEndpoint(source.Url, false))))
            throw new VaultProblem("备份中的订阅信息无效");
        var nextActive = VaultString(profile, "active");
        if (nextActive is null || !ids.Contains(nextActive)) nextActive = nextLines.FirstOrDefault()?.Id;
        var nextPinned = VaultString(profile, "pinned");
        if (nextPinned is not null && !ids.Contains(nextPinned)) nextPinned = null;

        var rules = new List<MacUserRule>();
        var sets = new List<RuleSet>();
        var mode = MacRuleEngine.RuleMode;
        if (profile["rules"] is JsonObject savedRules)
        {
            mode = VaultString(savedRules, "mode") ?? MacRuleEngine.RuleMode;
            if (mode is not (MacRuleEngine.RuleMode or MacRuleEngine.GlobalMode or MacRuleEngine.DirectMode))
                throw new VaultProblem("备份中的代理模式无效");
            rules.AddRange(VaultRules(savedRules["user"], "备份中的自定义规则无效"));
            if (savedRules["remote"] is { } remote)
            {
                if (remote is not JsonArray remoteSets) throw new VaultProblem("备份中的远程规则集无效");
                foreach (var item in remoteSets)
                {
                    if (item is not JsonObject saved) throw new VaultProblem("备份中的远程规则集无效");
                    var url = VaultString(saved, "url") ?? "";
                    var name = VaultString(saved, "name") ?? "";
                    var action = VaultString(saved, "action") ?? "MAIN";
                    if (!ValidEndpoint(url, true) || name.Length is < 1 or > 80 || action is not ("MAIN" or "DIRECT" or "REJECT"))
                        throw new VaultProblem("备份中的远程规则集地址或名称无效");
                    sets.Add(new RuleSet(VaultString(saved, "id") ?? Guid.NewGuid().ToString("N"), name, url, action,
                        VaultFlag(saved, "enabled"), VaultTime(saved, "updated"), [.. VaultRules(saved["rules"], "备份中的远程规则集无效")]));
                }
                if (sets.Count > 16) throw new VaultProblem("备份中的远程规则集过多");
            }
        }

        var settings = NewStrategy();
        string? preferred = null, secondary = null;
        if (profile["routing"] is JsonObject savedRouting)
        {
            preferred = VaultString(savedRouting, "preferred");
            secondary = VaultString(savedRouting, "secondary");
            if (preferred is not null && !ids.Contains(preferred)) preferred = null;
            if (secondary is not null && !ids.Contains(secondary)) secondary = null;
            if (preferred is not null && preferred == secondary) secondary = null;
            if (savedRouting["strategy"] is JsonObject savedStrategy)
            {
                try
                {
                    using var document = JsonDocument.Parse(savedStrategy.ToJsonString());
                    settings = ReadStrategy(document.RootElement);
                }
                catch (Exception error) when (error is InvalidDataException or JsonException or InvalidOperationException)
                {
                    throw new VaultProblem("备份中的线路策略无效");
                }
            }
        }

        if (profile["preferences"] is JsonObject prefs)
        {
            if ((prefs["parallel"]?.GetValue<int>() ?? 12) is < 2 or > 24 ||
                (prefs["timeout"]?.GetValue<int>() ?? 3) is < 2 or > 8 ||
                (prefs["interval"]?.GetValue<int>() ?? 15) is not (10 or 15 or 30 or 60) ||
                (prefs["appearance"]?["History"]?.GetValue<int>() ?? 60) is < 1 or > 500 ||
                (prefs["appearance"]?["Quota"]?.GetValue<int>() ?? 15) is < 0 or > 100 ||
                (prefs["appearance"]?["Days"]?.GetValue<int>() ?? 7) is < 0 or > 365 ||
                prefs["networks"] is JsonObject networks && networks.Count > 128)
                throw new VaultProblem("备份中的检测与桌面参数超出范围");
        }
        var diagnostics = profile["diagnostics"] as JsonObject;
        if (diagnostics != null)
        {
            var hosts = Strings(diagnostics["sites"]);
            if (hosts.Length > 32 || hosts.Any(h => SiteProbe.Validate(h) != h) ||
                Strings(diagnostics["pins"]).Any(pin => !hosts.Contains(pin)) ||
                (diagnostics["siteInterval"]?.GetValue<int>() ?? 30) is not (0 or 15 or 30 or 60 or 120 or 300) ||
                (diagnostics["siteTimeout"]?.GetValue<int>() ?? 6) is < 2 or > 30 ||
                (diagnostics["minutes"]?.GetValue<int>() ?? 30) is < 5 or > 1440)
                throw new VaultProblem("网站或解析巡检参数无效");
            var choices = Strings(diagnostics["picks"]);
            var groups = Strings(diagnostics["candidates"]);
            if (groups.Length != 3 || choices.Length is not (0 or 3) || diagnostics["networks"] is JsonObject map && map.Count > 32)
                throw new VaultProblem("备份 DNS 配置无效");
            for (var i = 0; i < groups.Length; i++)
                if (choices.Length == 3 && !DnsProbe.Servers(groups[i]).Contains(choices[i]))
                    throw new VaultProblem("所选 DNS 不在候选中");
        }
        VaultShape(diagnostics, ("smartDns", VaultKind.Bool), ("minutes", VaultKind.Number), ("domestic", VaultKind.String),
            ("candidates", VaultKind.Array), ("picks", VaultKind.Array), ("sites", VaultKind.Array), ("pins", VaultKind.Array),
            ("siteInterval", VaultKind.Number), ("siteTimeout", VaultKind.Number));
        if (profile["speed"] is JsonObject savedSpeed)
        {
            VaultShape(savedSpeed, ("budget", VaultKind.Number), ("daily", VaultKind.Number), ("source", VaultKind.String),
                ("custom", VaultKind.String), ("autoDay", VaultKind.String), ("autoUsed", VaultKind.Number),
                ("latencyColors", VaultKind.Array), ("downloadColors", VaultKind.Array), ("history", VaultKind.Array));
            var source = savedSpeed["source"]?.ToString() ?? "自动";
            var url = savedSpeed["custom"]?.ToString() ?? "";
            if (!SourcesForSpeed.Contains(source) || (source == "自定义" || url != "") && !ValidDownload(url))
                throw new VaultProblem("备份中的测速源无效");
            using var colors = JsonDocument.Parse(savedSpeed.ToJsonString());
            ReadColors(colors.RootElement, "latencyColors", latencyColors);
            ReadColors(colors.RootElement, "downloadColors", downloadColors);
            if (savedSpeed["history"] is JsonArray history)
                foreach (var item in history)
                {
                    if (item is not JsonObject row) throw new VaultProblem("备份中的测速历史无效");
                    VaultShape(row, ("id", VaultKind.String), ("at", VaultKind.String), ("attempts", VaultKind.Number),
                        ("passed", VaultKind.Number), ("low", VaultKind.Bool), ("source", VaultKind.String));
                }
        }

        var favoriteIds = new HashSet<string>(StringComparer.Ordinal);
        if (profile["favorites"] is JsonArray savedFavorites)
            foreach (var item in savedFavorites)
                if (item is JsonValue value && value.TryGetValue<string>(out var id) && ids.Contains(id)) favoriteIds.Add(id);

        var savedTheme = VaultString(profile, "theme");
        var savedLanguage = VaultString(profile, "language");
        var savedLayout = VaultString(profile, "layout");
        return new VaultPlan(nextSources.ToArray(), nextLines.ToArray(), nextActive, nextPinned, rules, sets, mode, settings,
            preferred, secondary, favoriteIds,
            savedTheme is "system" or "light" or "dark" ? savedTheme : theme,
            savedLanguage is "zh" or "tw" or "en" ? savedLanguage : language,
            savedLayout is "list" or "dense" or "cards" ? savedLayout : layout,
            VaultString(profile, "home") is { Length: <= 140 } home
                ? string.Join(' ', home.Split(' ').Where(HomeWidgets.Contains).Distinct())
                : homeLayout,
            profile["autoRefresh"] is JsonValue refresh && refresh.TryGetValue<bool>(out var auto) ? auto : autoRefresh,
            profile);
    }

    private static List<MacUserRule> VaultRules(JsonNode? node, string message)
    {
        if (node is null) return [];
        if (node is not JsonArray rows) throw new VaultProblem(message);
        try
        {
            using var document = JsonDocument.Parse(rows.ToJsonString());
            return [.. MacRuleEngine.Read(document.RootElement)];
        }
        catch (Exception error) when (IsVaultError(error) || error is JsonException)
        {
            throw new VaultProblem(message);
        }
    }

    private static void VaultShape(JsonObject? saved, params (string Key, VaultKind Kind)[] fields)
    {
        if (saved is null) return;
        foreach (var (key, kind) in fields)
        {
            if (saved[key] is not { } node) continue;
            var actual = node.GetValueKind();
            var matches = kind switch
            {
                VaultKind.Bool => actual is JsonValueKind.True or JsonValueKind.False,
                VaultKind.Number => actual == JsonValueKind.Number,
                VaultKind.String => actual == JsonValueKind.String,
                VaultKind.Array => actual == JsonValueKind.Array,
                _ => actual == JsonValueKind.Object
            };
            if (!matches) throw new VaultProblem("备份中的设置值无效");
        }
    }

    private JsonArray VaultDiff(JsonObject current, VaultPlan plan)
    {
        var rows = new JsonArray();
        void Add(bool changed, string item, string before, string after)
        {
            if (changed) rows.Add((JsonNode)new JsonObject { ["item"] = item, ["before"] = before, ["after"] = after });
        }
        string Count(int value) => value.ToString(CultureInfo.InvariantCulture) + " 项";
        var savedRules = current["rules"] as JsonObject;
        var savedRouting = current["routing"] as JsonObject;
        var savedDiagnostics = current["diagnostics"] as JsonObject;
        var savedSpeed = current["speed"] as JsonObject;
        var nextDiagnostics = plan.Profile["diagnostics"] as JsonObject;
        var savedActive = VaultString(current, "active");
        var savedPinned = VaultString(current, "pinned");
        Add(VaultCount(current["sources"]) != plan.Sources.Length, "订阅 / 本地来源",
            Count(VaultCount(current["sources"])), Count(plan.Sources.Length));
        Add(VaultCount(current["lines"]) != plan.Lines.Length, "线路", Count(VaultCount(current["lines"])), Count(plan.Lines.Length));
        Add(savedActive != plan.Active, "主线路", savedActive ?? "未选择", plan.Active ?? "未选择");
        Add(savedPinned != plan.Pinned, "主线固定", savedPinned ?? "未固定", plan.Pinned ?? "未固定");
        var savedMode = VaultString(savedRules, "mode");
        Add(savedMode != plan.RoutingMode, "代理模式", VaultMode(savedMode), VaultMode(plan.RoutingMode));
        Add(VaultCount(savedRules?["user"]) != plan.Rules.Count, "自定义规则",
            Count(VaultCount(savedRules?["user"])), Count(plan.Rules.Count));
        Add(VaultCount(savedRules?["remote"]) != plan.RuleSets.Count, "远程规则集",
            Count(VaultCount(savedRules?["remote"])), Count(plan.RuleSets.Count));
        Add(VaultCount(current["favorites"]) != plan.Favorites.Count, "收藏",
            Count(VaultCount(current["favorites"])), Count(plan.Favorites.Count));
        var savedDns = VaultFlag(savedDiagnostics, "smartDns");
        var nextDns = VaultFlag(nextDiagnostics, "smartDns");
        Add(savedDns != nextDns, "智能 DNS", savedDns ? "开启" : "关闭", nextDns ? "开启" : "关闭");
        Add(VaultCount(savedDiagnostics?["sites"]) != VaultCount(nextDiagnostics?["sites"]), "网站检测列表",
            Count(VaultCount(savedDiagnostics?["sites"])), Count(VaultCount(nextDiagnostics?["sites"])));
        var savedTheme = VaultString(current, "theme");
        var savedLanguage = VaultString(current, "language");
        var savedLayout = VaultString(current, "layout");
        Add(savedTheme != plan.Theme || savedLanguage != plan.Language || savedLayout != plan.Layout, "界面偏好",
            (savedTheme ?? "system") + " · " + (savedLanguage ?? "zh") + " · " + (savedLayout ?? "list"),
            plan.Theme + " · " + plan.Language + " · " + plan.Layout);
        var savedAuto = VaultFlag(current, "autoRefresh");
        Add(savedAuto != plan.AutoRefresh, "自动更新订阅", savedAuto ? "开启" : "关闭", plan.AutoRefresh ? "开启" : "关闭");
        Add(VaultNumber(savedSpeed, "budget") != VaultNumber(plan.Profile["speed"] as JsonObject, "budget"), "测速流量预算",
            VaultNumber(savedSpeed, "budget").ToString(CultureInfo.InvariantCulture) + " MiB",
            VaultNumber(plan.Profile["speed"] as JsonObject, "budget").ToString(CultureInfo.InvariantCulture) + " MiB");
        var savedStrategy = VaultString(savedRouting?["strategy"] as JsonObject, "Mode");
        var nextStrategy = VaultString(plan.Strategy, "Mode");
        Add(savedStrategy != nextStrategy, "线路策略", VaultStrategy(savedStrategy), VaultStrategy(nextStrategy));
        var next = plan.Profile;
        void Compare(string label, JsonNode? old, JsonNode? value)
        {
            if (!JsonNode.DeepEquals(old, value)) Add(true, label, "当前配置", "内容或顺序变化");
        }
        JsonArray Sources(JsonObject profile)
        {
            var result = new JsonArray();
            foreach (var row in profile["sources"]!.AsArray())
            {
                var fields = row!.DeepClone().AsObject();
                foreach (var field in new[] { "key", "updated", "usage", "percent", "expires", "integrity", "originalBody" }) fields.Remove(field);
                result.Add((JsonNode)fields);
            }
            return result;
        }
        Compare("来源、订阅地址及请求参数", Sources(current), Sources(next));
        var before = current["lines"]!.AsArray().Select(ReadLine).ToArray();
        string[] Fingerprints(Line[] nodes) => nodes.Select(l => l.Identity + "/" + l.Name + "/" + l.Alias).ToArray();
        Add(!Fingerprints(before).SequenceEqual(Fingerprints(plan.Lines)), "节点配置、名称及备注", "当前节点", "内容或顺序变化");
        string? Signature(Line[] nodes, string? id) => nodes.FirstOrDefault(l => l.Id == id)?.Identity;
        foreach (var field in new[] { "active", "pinned", "preferred", "secondary", "googleLine", "aiLine" })
        {
            var root = field is "active" or "pinned";
            var old = (root ? current : savedRouting)?[field]?.ToString();
            var value = (root ? next : next["routing"])?[field]?.ToString();
            var label = field switch { "active" => "主线", "pinned" => "固定线路", "preferred" => "第一备用",
                "secondary" => "第二备用", "googleLine" => "Google", _ => "AI" };
            Add(Signature(before, old) != Signature(plan.Lines, value), label + "节点签名", "当前选择", "已变化");
        }
        var oldFavorites = Strings(current["favorites"]).ToHashSet();
        Add(!before.Where(l => oldFavorites.Contains(l.Id)).Select(l => l.Identity).ToHashSet()
            .SetEquals(plan.Lines.Where(l => plan.Favorites.Contains(l.Id)).Select(l => l.Identity)), "收藏线路", "当前收藏", "内容变化");
        Compare("自定义规则内容与优先级", savedRules?["user"], next["rules"]?["user"]);
        Compare("远程规则地址、动作及缓存", savedRules?["remote"], next["rules"]?["remote"]);
        Compare("地区、服务分流、过滤与排除", current["traffic"], next["traffic"]);
        Compare("选线、端口、探测和 TUN 参数", savedRouting?["strategy"], next["routing"]?["strategy"]);
        Compare("DNS 候选与网站检测", savedDiagnostics, nextDiagnostics);
        Compare("启动、通知、界面和后台偏好", current["preferences"], next["preferences"]);
        Compare("首页布局", current["home"], next["home"]);
        foreach (var key in new[] { "source", "custom", "daily", "autoCandidates", "latencyColors", "downloadColors" })
            Compare(key switch { "source" => "测速源", "custom" => "自定义测速地址", "daily" => "每日预算",
                "autoCandidates" => "自动候选", "latencyColors" => "延迟分档", _ => "速度分档" },
                savedSpeed?[key], next["speed"]?[key]);
        Add(plan.Rules.Concat(plan.RuleSets.SelectMany(s => s.Rules)).Any(r => r.Type == "PROCESS-NAME"),
            "跨平台进程规则", "进程名因系统而异", "请核对应用名称与规则动作");
        return rows;
    }

    private static string VaultText(JsonElement message, string field, int max)
    {
        if (message.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { } text && text.Length <= max) return text;
        throw new VaultProblem("操作参数无效");
    }

    private static string? VaultString(JsonObject? saved, string key) =>
        saved?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool VaultFlag(JsonObject? saved, string key) =>
        saved?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static int VaultNumber(JsonObject? saved, string key) =>
        saved?[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

    private static int VaultCount(JsonNode? node) => node is JsonArray array ? array.Count : 0;

    private static DateTime VaultTime(JsonObject saved, string key) =>
        saved[key] is JsonValue value && value.TryGetValue<DateTime>(out var time) ? time : default;

    private static string VaultMode(string? mode) => mode switch
    {
        MacRuleEngine.GlobalMode => "全局", MacRuleEngine.DirectMode => "直连", _ => "规则"
    };

    private static string VaultStrategy(string? mode) => mode switch
    {
        "manual" => "手动", "performance" => "综合优选", "speed" => "速度优先", "latency" => "延迟优先", _ => "稳定优先"
    };

    private static bool IsVaultError(Exception error) =>
        error is VaultProblem or IOException or UnauthorizedAccessException or CryptographicException or JsonException
            or InvalidDataException or InvalidOperationException or FormatException;
}
