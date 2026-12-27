using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private readonly Dictionary<string, DateTime> nextSourceAttempt = new(StringComparer.Ordinal);
    private Task? maintenance;
    private bool autoRefresh = true;
    private DateTime quietUntil;
    private double rateDown, rateUp;
    private DateTime startedCapture;
    private bool DeferDownloads => LowPowerMode?.Invoke() == true || DateTime.UtcNow < quietUntil;
    internal bool ReduceProbes => DeferDownloads || speedStop is not null;

    private static string Rate(double amount) => amount >= 1048576 ? $"{amount / 1048576:F1} MB/s" :
        amount >= 1024 ? $"{amount / 1024:F1} KB/s" : $"{amount:F0} B/s";
    private DateTime nextDnsCheck, nextRuleCheck;
    private readonly Dictionary<string, DateTime> retryRule = new(StringComparer.Ordinal);

    internal string? DueRule(DateTime now)
    {
        if (now < nextRuleCheck) return null;
        nextRuleCheck = now.AddMinutes(2);
        var due = ruleSets.FirstOrDefault(set => set.Enabled && now - set.Updated >= TimeSpan.FromDays(1)
            && retryRule.GetValueOrDefault(set.Id) <= now);
        if (due is null) return null;
        retryRule[due.Id] = now.AddHours(1);
        return due.Id;
    }

    public const string SupportAddress = "https://afdian.com/a/LeemonWorks";

    private void ResetNetworkMeasurements()
    {
        RecoveryUntil = DateTime.UtcNow.AddSeconds(15);
        downloadLimits.Clear();
        foreach (var record in exitJournal.Values)
            if (record.LastFailure != default) { record.RecoveredCount = 0; exitDirty = true; }
        ResetMainExit();
        healthSamples.Clear();
        healthStreaks.Clear();
        siteSamples.Clear();
        directSamples.Clear();
        comparisons.Clear();
        lastReadings.Clear();
        lastDownloads.Clear();
        delays.Clear();
        exitSampled.Clear();
        routeQuality.Clear();
        routePolicy.ResetImprovement();
        challenger = null;
        dnsVerified = false;
        nextDnsCheck = default;
        dnsChecked = default;
        duplicateRevision = 0;
        lastHealthTick = default;
        rateSampleAt = default;
        quietUntil = default;
        rateDown = rateUp = 0;
    }

    public async Task NetworkChangedAsync(CancellationToken token)
    {
        await commands.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (disposed) return;
            IdentifyNetwork();
            if (speedStop is not null)
            {
                lock (sync) speedStop?.Cancel();
                if (running is not null) await running.ConfigureAwait(false);
            }
            lock (sync) siteStop?.Cancel();
            if (siteJob is not null) await siteJob.ConfigureAwait(false);
            ResetNetworkMeasurements();
            if (await RecoverCoreAsync(DateTime.UtcNow, token).ConfigureAwait(false)) return;
            if (core is null || active is null) { Publish(); return; }
            if (ownedSystemProxy && systemProxy is not null)
            {
                try { await systemProxy.SetAsync(core.ProxyPort).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Publish("系统代理未能重新确认，请检查网络设置。"); }
            }
            if (core.TunActive) await VerifyNetworkPathAsync(core, token).ConfigureAwait(false);
            var health = await ProbeRouteAsync(core, active, token).ConfigureAwait(false);
            Publish(health.LastMs > 0 ? "网络已恢复，原线路验证通过。" : "原线路尚未恢复，等待重试。");
        }
        catch (Exception e) when (IsProfileError(e) || e is HttpRequestException or OperationCanceledException)
        { if (!token.IsCancellationRequested) Publish("网络恢复检测未完成，稍后重试。"); }
        finally { commands.Release(); }
    }

    private int controlFailures, restartCount;
    private DateTime nextRestart, restartWindow;

    internal async Task<bool> RecoverCoreAsync(DateTime now, CancellationToken token)
    {
        if (core is not { } prior || active is null || !prior.Dead && controlFailures < 4) return false;
        if (now < nextRestart) return true;
        if (now >= restartWindow)
        {
            restartCount = 0;
            restartWindow = now.AddMinutes(5);
        }
        if (++restartCount > 3)
        {
            nextRestart = restartWindow;
            if (prior.Dead) await RestoreDeadProxyAsync().ConfigureAwait(false);
            Publish("内核连续恢复失败，暂停重试至 " + nextRestart.ToLocalTime().ToString("HH:mm:ss"));
            return true;
        }
        nextRestart = now.AddSeconds(12);
        lock (sync) { speedStop?.Cancel(); siteStop?.Cancel(); }
        if (running is not null) await running.ConfigureAwait(false);
        if (siteJob is not null) await siteJob.ConfigureAwait(false);
        bool hadTun = prior.TunSocket is not null;
        var settings = CoreSettings(tun: false);
        var fixedPort = StrategyNumber("Port");
        settings["mixed-port"] = prior.Dead ? prior.ProxyPort : 0;
        CoreProcess? replacement = null;
        try
        {
            var nodes = lines.Select(line => line.Config).ToArray();
            try { replacement = await CoreProcess.StartAsync(executable, nodes, token, settings).ConfigureAwait(false); }
            catch (IOException error) when (fixedPort == 0 && prior.Dead && error.InnerException is System.Net.Sockets.SocketException)
            {
                // The OS may retain the old socket after a crash. Only an automatic port can move.
                settings["mixed-port"] = 0;
                replacement = await CoreProcess.StartAsync(executable, nodes, token, settings).ConfigureAwait(false);
            }
            await replacement.SelectLineAsync(routePaused ? "REJECT" : active, token).ConfigureAwait(false);
            if (ownedSystemProxy && systemProxy is not null) await systemProxy.SetAsync(replacement.ProxyPort).ConfigureAwait(false);
            lock (sync)
            {
                core = replacement;
                replacement = null;
                controlFailures = 0;
                pending = null;
                removal = null;
                generation++;
                ResetNetworkMeasurements();
            }
        }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (prior.Dead) await RestoreDeadProxyAsync().ConfigureAwait(false);
            Publish("内核未能恢复，将稍后重试。");
            return true;
        }
        finally { if (replacement is not null) await replacement.DisposeAsync().ConfigureAwait(false); }
        await prior.DisposeAsync().ConfigureAwait(false);
        if (fixedPort != 0 && core.ProxyPort != fixedPort) await SetRuntimePortAsync(fixedPort).ConfigureAwait(false);
        var notice = hadTun ? "内核已恢复。TUN 已断开，请重新授权开启。" : "内核已恢复，保留原线路。";
        if (prior.ProxyPort != core.ProxyPort) notice += $"本地端口已改为 {core.ProxyPort}。";
        Publish(notice);
        return true;
    }

    private async Task RestoreDeadProxyAsync()
    {
        if (!ownedSystemProxy || systemProxy is null) return;
        await systemProxy.RestoreAsync().ConfigureAwait(false);
        ownedSystemProxy = false;
    }

    private void StartMaintenance()
    {
        if (allowMaintenance && maintenance is null)
        {
            IdentifyNetwork();
            maintenance = MaintainAsync(lifetime.Token);
        }
    }

    private void SaveMaintenancePreferences(JsonElement message)
    {
        var interval = Int(message, "interval");
        var timeout = Int(message, "timeout");
        var parallel = Int(message, "parallel");
        if (interval is not (10 or 15 or 30 or 60) || timeout is < 2 or > 8 || parallel is < 2 or > 24)
        { Publish("检测参数无效。"); return; }
        var boot = Bool(message, "boot");
        var previousBoot = LoginEnabled?.Invoke();
        var previous = (probeInterval, probeTimeout, probeParallel, autoRefresh, connectOnStart, notifyExit, warnUsage);
        var changedLogin = false;
        try
        {
            VaultSnapshotBeforeChange("settings");
            if (previousBoot.HasValue && previousBoot != boot && SetLoginEnabled is not null)
            {
                SetLoginEnabled(boot);
                changedLogin = true;
            }
            probeInterval = interval;
            probeTimeout = timeout;
            probeParallel = parallel;
            autoRefresh = Bool(message, "auto");
            connectOnStart = Bool(message, "connect");
            notifyExit = Bool(message, "notify");
            warnUsage = Bool(message, "warn");
            lock (sync) SaveProfile(sources, lines, active, pinned);
        }
        catch (Exception error) when (IsProfileError(error))
        {
            (probeInterval, probeTimeout, probeParallel, autoRefresh, connectOnStart, notifyExit, warnUsage) = previous;
            if (changedLogin)
            {
                try { SetLoginEnabled!(previousBoot!.Value); }
                catch (Exception rollback) when (IsProfileError(rollback))
                { Publish("设置保存失败，登录项未能还原，请在系统设置中检查。"); return; }
            }
            Publish("设置未保存，请检查登录项授权和配置存储。");
            return;
        }
        nextSourceAttempt.Clear();
        Publish();
        Send(new JsonObject { ["kind"] = "preferencesSaved" });
    }

    private async Task MaintainAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!await commands.WaitAsync(0, token).ConfigureAwait(false)) continue;
                try
                {
                    if (disposed) return;
                    var period = core is null && sources.Length == 0 ? 30 : ReduceProbes && windowHidden && !routePaused
                        ? Math.Min(15, probeInterval) : 5;
                    if (timer.Period.TotalSeconds != period) timer.Period = TimeSpan.FromSeconds(period);
                    if (core is null && await StartCachedCoreAsync(DateTime.UtcNow, token).ConfigureAwait(false))
                    {
                        if (connectOnStart && !ownedSystemProxy && core is not null && active is not null &&
                            (await ProbeRouteAsync(core, active, token).ConfigureAwait(false)).LastMs > 0)
                            await ToggleSystemProxyAsync().ConfigureAwait(false);
                        Publish("内核已启动，已恢复缓存线路。");
                    }
                    if (await RecoverCoreAsync(DateTime.UtcNow, token).ConfigureAwait(false)) continue;
                    if (pending is not null || removal is not null || speedStop is not null || siteStop is not null) continue;
                    var now = DateTime.UtcNow;
                    if (automaticUpdates && now >= nextUpdate) await CheckMacUpdateAsync(false, token).ConfigureAwait(false);
                    if (autoRefresh) await RefreshOneDueSourceAsync(now, token).ConfigureAwait(false);
                    if (smartDns && core is not null && dnsCandidates.Length == 3 && now >= nextDnsCheck &&
                        now - dnsChecked >= TimeSpan.FromMinutes(dnsMinutes))
                    {
                        nextDnsCheck = now.AddMinutes(dnsMinutes);
                        using var request = JsonDocument.Parse(new JsonObject
                        {
                            ["enabled"] = true, ["minutes"] = dnsMinutes, ["domestic"] = dnsSuffixes,
                            ["candidates"] = JsonNodes.FromStrings(dnsCandidates)
                        }.ToJsonString());
                        await DiagnosticCommandAsync("smartDns", request.RootElement).ConfigureAwait(false);
                    }
                    if (DueRule(now) is { } due)
                    {
                        using var request = JsonDocument.Parse(new JsonObject { ["command"] = "update", ["id"] = due }.ToJsonString());
                        await RuleCommandAsync("remoteRules", request.RootElement).ConfigureAwait(false);
                    }
                    if (monitorVisible || Connected || processDetails) await RefreshMonitorAsync(token).ConfigureAwait(false);
                    if (controlFailures > 0 && (monitorVisible || Connected)) continue;
                    await MaintainRoutesAsync(now, token).ConfigureAwait(false);
                    if (!ReduceProbes)
                    {
                        await CheckDuplicateAsync(token).ConfigureAwait(false);
                        await MaintainExitsAsync(now, token).ConfigureAwait(false);
                        ConsiderScheduledDownload(now);
                    }
                    if (monitorVisible && !monitorPaused || Connected) Publish();
                    if (!ReduceProbes && speedStop is null && (ownedSystemProxy || core?.TunActive == true) && scene != "pause" && siteInterval > 0 && now >= siteNext)
                    {
                        siteNext = now.AddSeconds(scene == "metered" ? Math.Max(60, siteInterval) : siteInterval);
                        SiteCommand("testSites", default);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { Publish("后台检测超时，稍后重试。"); }
                catch (Exception error) when (IsProfileError(error) || error is HttpRequestException)
                { Publish("后台刷新未完成，稍后重试。"); }
                finally { commands.Release(); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task RefreshOneDueSourceAsync(DateTime now, CancellationToken token)
    {
        var index = Array.FindIndex(sources, source => source.Url.Length != 0 && source.Hours > 0 &&
            (source.Updated is null || now - source.Updated.Value.ToUniversalTime() >= TimeSpan.FromHours(source.Hours)) &&
            nextSourceAttempt.GetValueOrDefault(source.Key) <= now);
        if (index < 0) return;
        var source = sources[index];
        // Throttle retries and keep a user's pending import or update preview intact.
        nextSourceAttempt[source.Key] = now.AddHours(1);
        importing = true;
        Publish();
        try
        {
            var before = lines.Where(line => line.SourceKey == source.Key).ToArray();
            var (replacement, body) = await FetchSourceAsync(source).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var issues = new List<string>();
            var next = ParseSource(replacement, body, before, issues);
            if (next.Length == 0) throw new InvalidDataException("订阅未返回可导入线路");
            if (NeedsConfirmation(before, next))
                throw new InvalidDataException("发现线路明显变化，请手动预览更新后确认");
            var nextSources = sources.ToArray();
            nextSources[index] = replacement;
            await ApplySourcesAsync(nextSources, lines.Where(line => line.SourceKey != source.Key).Concat(next).ToArray(), null).ConfigureAwait(false);
        }
        catch (InvalidDataException error) { sourceErrors[source.Key] = error.Message; }
        finally { importing = false; Publish(); }
    }
}
