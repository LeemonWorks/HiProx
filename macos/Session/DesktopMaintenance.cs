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
    internal bool ReduceProbes => LowPowerMode?.Invoke() == true || DateTime.UtcNow < quietUntil ||
        speedStop is not null;

    private static string Rate(double amount) => amount >= 1048576 ? $"{amount / 1048576:F1} MB/s" :
        amount >= 1024 ? $"{amount / 1024:F1} KB/s" : $"{amount:F0} B/s";
    private DateTime nextDnsCheck, nextRuleCheck;

    public const string SupportAddress = "https://afdian.com/a/LeemonWorks";

    private void ResetNetworkMeasurements()
    {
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
        try { VaultSnapshotBeforeChange("settings"); }
        catch (IOException error) { Publish(error.Message); return; }
        var interval = Int(message, "interval");
        var timeout = Int(message, "timeout");
        var parallel = Int(message, "parallel");
        if (interval is not (10 or 15 or 30 or 60) || timeout is < 2 or > 8 || parallel is < 2 or > 24)
        { Publish("检测参数无效。"); return; }
        var boot = Bool(message, "boot");
        if (LoginEnabled is not null && LoginEnabled() != boot) SetLoginEnabled?.Invoke(boot);
        probeInterval = interval;
        probeTimeout = timeout;
        probeParallel = parallel;
        autoRefresh = Bool(message, "auto");
        connectOnStart = Bool(message, "connect");
        notifyExit = Bool(message, "notify");
        warnUsage = Bool(message, "warn");
        nextSourceAttempt.Clear();
        SaveAndPublish();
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
                    if (autoRefresh && now >= nextRuleCheck &&
                        ruleSets.FirstOrDefault(set => set.Enabled && now - set.Updated >= TimeSpan.FromDays(1)) is { } due)
                    {
                        nextRuleCheck = now.AddHours(1);
                        using var request = JsonDocument.Parse(new JsonObject { ["command"] = "update", ["id"] = due.Id }.ToJsonString());
                        await RuleCommandAsync("remoteRules", request.RootElement).ConfigureAwait(false);
                    }
                    if (monitorVisible || Connected) await RefreshMonitorAsync(token).ConfigureAwait(false);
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
