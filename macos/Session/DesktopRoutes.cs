using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private static readonly (string Name, int Default, int Min, int Max)[] StrategyNumbers =
    [
        ("CooldownMinutes",15,0,120), ("ProtectionMinutes",10,0,120), ("RecoverySuccesses",5,1,10),
        ("MainTimeoutSeconds",8,1,8), ("FailoverFailures",3,1,10), ("Backup1Seconds",60,5,80),
        ("Backup2Seconds",60,5,80), ("OrdinarySeconds",900,10,3600), ("BackgroundParallel",4,1,12),
        ("KeepAliveSeconds",0,0,600), ("KeepAliveIdle",0,0,3600), ("Mtu",0,0,9000), ("UdpTimeout",0,0,600)
    ];
    private static readonly string[] Modes = ["manual", "stable", "performance", "speed", "latency"];
    private readonly Dictionary<string, Quality> routeQuality = new(StringComparer.Ordinal);
    internal DateTime RecoveryUntil { get; private set; }

    private bool Recovered(string id, DateTime now) =>
        JournalOf(id).Recovered(now, StrategyNumber("CooldownMinutes"), StrategyNumber("RecoverySuccesses"));

    private void Quarantine(string id, DateTime now)
    {
        var record = JournalOf(id);
        record.LastFailure = now;
        record.RecoveredCount = 0;
        exitDirty = true;
    }
    private readonly Policy routePolicy = new();
    private readonly Engine ranking = new();
    private readonly HashSet<string> failedPrimaries = [];
    private string? challenger;
    private JsonObject strategy = NewStrategy();
    private string? preferredBackup, secondaryBackup;
    private bool routePaused;
    private DateTime lastHealthTick;
    private static JsonObject NewStrategy()
    {
        var settings = new JsonObject
        {
            ["Mode"] = "stable", ["SameRegion"] = false, ["StopOnExhaustion"] = false, ["DownloadMinutes"] = 0,
            ["TcpConcurrent"] = true, ["IPv6"] = true, ["TestUrl"] = "", ["AlternateUrl"] = "",
            ["Dns"] = "", ["NodeDns"] = "", ["TunStack"] = "mixed", ["Port"] = 0
        };
        foreach (var (name, value, _, _) in StrategyNumbers) settings[name] = value;
        return settings;
    }

    private string StrategyMode => strategy["Mode"]!.GetValue<string>();
    private int StrategyNumber(string key) => strategy[key]!.GetValue<int>();
    private bool StrategyBool(string key) => strategy[key]!.GetValue<bool>();

    private async Task StrategyCommandAsync(JsonElement message, bool save)
    {
        string? error = null;
        if (save)
        {
            var previous = strategy;
            var applied = false;
            var selection = routePaused ? "REJECT" : active;
            try
            {
                if (!message.TryGetProperty("strategy", out var value) || value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("缺少线路策略设置");
                if (speedStop is not null || siteStop is not null)
                    throw new InvalidDataException("请先结束测速或网站检测。");
                var next = ReadStrategy(value);
                bool Changed(string key) => !JsonNode.DeepEquals(previous[key], next[key]);
                var tunChanged = Changed("TunStack") || Changed("Mtu") || Changed("UdpTimeout") || Changed("IPv6");
                var reload = tunChanged || Changed("Dns") || Changed("NodeDns") || Changed("KeepAliveSeconds") ||
                    Changed("KeepAliveIdle") || Changed("TcpConcurrent");
                if (tunChanged && core?.TunActive == true)
                    throw new InvalidDataException("更改虚拟网卡参数需要重新授权。请先关闭 TUN，保存后再开启。");
                strategy = next;
                strategy["Port"] = previous["Port"]!.DeepClone();
                VaultSnapshotBeforeChange("routing");
                if (reload && core is not null)
                {
                    await core.ReconfigureAsync(CoreSettings(), selection, lifetime.Token).ConfigureAwait(false);
                    applied = true;
                }
                SaveProfile(sources, lines, active, pinned);
                routePolicy.Selected(DateTime.UtcNow, StrategyNumber("ProtectionMinutes"));
                if (Changed("TestUrl") || Changed("AlternateUrl"))
                {
                    routeQuality.Clear();
                    delays.Clear();
                }
                if (Changed("DownloadMinutes")) nextScheduledDownload = default;
                lastHealthTick = default;
                Publish("线路策略已保存。");
            }
            catch (Exception failure) when (IsProfileError(failure) || failure is HttpRequestException or OperationCanceledException)
            {
                strategy = previous;
                error = failure is InvalidDataException ? failure.Message : "线路策略未能应用。";
                if (applied && core is not null)
                {
                    try { await core.ReconfigureAsync(CoreSettings(), selection, lifetime.Token).ConfigureAwait(false); }
                    catch (Exception rollback) when (rollback is HttpRequestException or OperationCanceledException)
                    { error = "内核未确认恢复旧策略，请重新打开 HiProx。"; }
                }
            }
        }
        Send(new JsonObject
        {
            ["kind"] = "strategyReply", ["request"] = Int(message, "request"), ["error"] = error,
            ["saved"] = save && error is null, ["strategy"] = strategy.DeepClone(), ["online"] = core is null ? null : JsonValue.Create(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
        });
    }

    private static JsonObject ReadStrategy(JsonElement value)
    {
        var settings = NewStrategy();
        var port = Int(value, "Port");
        if (port is >= 1024 and <= 65535) settings["Port"] = port;
        foreach (var field in new[] { "Mode", "TestUrl", "AlternateUrl", "Dns", "NodeDns", "TunStack" })
            if (value.TryGetProperty(field, out var supplied) && supplied.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"线路策略参数 {field} 格式无效");
        var mode = String(value, "Mode");
        if (mode is not null && !Modes.Contains(mode)) throw new InvalidDataException("无效的线路策略");
        if (mode is not null) settings["Mode"] = mode;
        foreach (var (key, _, min, max) in StrategyNumbers)
        {
            if (!value.TryGetProperty(key, out var input)) continue;
            if (input.ValueKind != JsonValueKind.Number || !input.TryGetInt32(out var number) || number < min || number > max)
                throw new InvalidDataException($"线路策略参数 {key} 超出范围");
            settings[key] = number;
        }
        if (settings["Backup2Seconds"]!.GetValue<int>() < settings["Backup1Seconds"]!.GetValue<int>())
            throw new InvalidDataException("第二备用周期不能短于第一备用");
        foreach (var key in new[] { "SameRegion", "StopOnExhaustion", "TcpConcurrent", "IPv6" })
        {
            if (!value.TryGetProperty(key, out var input)) continue;
            if (input.ValueKind is not (JsonValueKind.False or JsonValueKind.True))
                throw new InvalidDataException($"线路策略参数 {key} 无效");
            settings[key] = input.GetBoolean();
        }
        var minutes = Int(value, "DownloadMinutes");
        if (value.TryGetProperty("DownloadMinutes", out _))
        {
            if (minutes is not (0 or 60 or 180 or 360)) throw new InvalidDataException("下载测速间隔无效");
            settings["DownloadMinutes"] = minutes;
        }
        foreach (var key in new[] { "TestUrl", "AlternateUrl", "Dns", "NodeDns" })
        {
            var text = (String(value, key) ?? "").Trim();
            if (key is "Dns" or "NodeDns")
            {
                var values = text.Split([',', '，', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
                if (values.Length > 4 || values.Any(server => server.Length > 512 || !IPAddress.TryParse(server, out _) && !ValidEndpoint(server, true)))
                    throw new InvalidDataException("DNS 最多填写 4 个 IP 地址或 HTTPS DoH URL");
                settings[key] = string.Join(", ", values);
            }
            else
            {
                if (text.Length > 0 && !ValidEndpoint(text, false)) throw new InvalidDataException("测速地址无效");
                settings[key] = text;
            }
        }
        var stack = String(value, "TunStack");
        if (stack is not null and not ("mixed" or "system" or "gvisor")) throw new InvalidDataException("无效的 TUN 协议栈");
        if (stack is not null) settings["TunStack"] = stack;
        foreach (var (key, minimum) in new[] { ("KeepAliveSeconds", 15), ("KeepAliveIdle", 15), ("Mtu", 1280), ("UdpTimeout", 10) })
        {
            var number = settings[key]!.GetValue<int>();
            if (number > 0 && number < minimum) throw new InvalidDataException($"线路策略参数 {key} 超出范围");
        }
        return settings;
    }

    private static bool ValidEndpoint(string text, bool httpsOnly) => text.Length <= 2048 &&
        !text.Any(char.IsWhiteSpace) && !text.Contains('\\') && Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || !httpsOnly && uri.Scheme == Uri.UriSchemeHttp) &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private async Task ChangeBackupAsync(JsonElement message, string op)
    {
        var id = String(message, "id");
        if (op is "backup" or "backup2" && (id == active || !BackupOrder(false).Contains(id)))
        {
            Publish("请选择当前主线以外的备用线路。");
            return;
        }
        if (op is "backup" or "backup2")
        {
            var other = op == "backup" ? secondaryBackup : preferredBackup;
            if (id == null || core is null || speedStop != null || siteStop != null ||
                other != null && SignatureOf(other) == SignatureOf(id))
            { Publish("两个备用位置须使用不同节点，请先结束检测。"); return; }
            if ((await ProbeRouteAsync(core, id, lifetime.Token).ConfigureAwait(false)).LastMs <= 0)
            { Publish("备用线路探测失败，原设置已保留。"); return; }
        }
        var previous = (preferredBackup, secondaryBackup, missing1, missing2);
        if (op is "backup" or "clearBackup") missing1 = null; else missing2 = null;
        if (op is "backup" or "clearBackup") preferredBackup = op == "backup" ? id : null;
        else secondaryBackup = op == "backup2" ? id : null;
        if (preferredBackup == secondaryBackup && id is not null)
        {
            if (op == "backup") secondaryBackup = null;
            else preferredBackup = null;
        }
        SaveAndPublish("备用线路设置已保存。", () => (preferredBackup, secondaryBackup, missing1, missing2) = previous);
    }

    private IEnumerable<string> BackupOrder(bool restrictToConfigured = true)
    {
        var original = lines.FirstOrDefault(line => line.Id == active);
        var region = original?.Region;
        var eligible = lines.Where(line => !line.IsNotice && line.Id != active && !excluded.Contains(line.Id) &&
            line.Identity != original?.Identity &&
            (!restrictToConfigured || !StrategyBool("StopOnExhaustion") || line.Id == preferredBackup || line.Id == secondaryBackup) &&
            (!traffic.Strict || traffic.Region.Length == 0 || line.Region == traffic.Region) &&
            (!StrategyBool("SameRegion") || region is not (null or "其他") && region == line.Region));
        return eligible.OrderByDescending(line => line.Id == preferredBackup)
            .ThenByDescending(line => line.Id == secondaryBackup)
            .ThenByDescending(line => line.Region == traffic.Region)
            .ThenByDescending(line => standbySignatures.Contains(line.Identity))
            .ThenBy(line => Diversity(line, original))
            .ThenByDescending(line => exitJournal.GetValueOrDefault(line.Identity)?.Score ?? routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0)
            .DistinctBy(line => line.Identity).Select(line => line.Id);
    }

    internal int ProbePeriod(int slot, int failures)
    {
        if (slot >= 2) return Math.Min(3600, StrategyNumber("OrdinarySeconds") * (1 + Math.Min(3, failures)));
        var seconds = StrategyNumber(slot == 0 ? "Backup1Seconds" : "Backup2Seconds");
        return routePaused ? Math.Min(10, seconds) : Math.Min(120, seconds * Math.Clamp(failures, 1, 4));
    }

    internal int BackgroundLimit => ReduceProbes ? 1 : Math.Min(probeParallel, StrategyNumber("BackgroundParallel"));

    internal async Task MaintainRoutesAsync(DateTime now, CancellationToken token)
    {
        if (core is not { } current || active is not { } main || speedStop is not null) return;
        if (allowMaintenance && !PhysicalNetworkAvailable(current.TunActive)) return;
        if (lastHealthTick != default && now - lastHealthTick > TimeSpan.FromSeconds(70))
        {
            foreach (var quality in routeQuality.Values) quality.ResetFailureStreak();
            routePolicy.ResetImprovement();
        }
        if (now < RecoveryUntil)
        {
            if (!routeQuality.ContainsKey(main)) await ProbeRouteAsync(current, main, token).ConfigureAwait(false);
            return;
        }
        var failures = routeQuality.GetValueOrDefault(main)?.ConfirmedFailures ?? 0;
        var tick = routePaused ? 5 : failures > 0 && pinned is null && StrategyMode != "manual"
            ? Math.Min(15, failures + 2) : probeInterval;
        var mainDue = now - lastHealthTick >= TimeSpan.FromSeconds(tick);
        if (selectorUncertain)
        {
            await current.SelectLineAsync(routePaused ? "REJECT" : main, token).ConfigureAwait(false);
            selectorUncertain = false;
        }
        var standbyIds = BackupOrder().ToArray();
        var background = ReduceProbes && failures == 0 ? Array.Empty<string>() : standbyIds;
        var candidates = background.Select((id, slot) => (Id: id, Slot: slot, Quality: routeQuality.GetValueOrDefault(id)))
            .Where(item => (!ReduceProbes || item.Slot < 2) && (item.Quality is null ||
                now - item.Quality.LastAt >= TimeSpan.FromSeconds(ProbePeriod(item.Slot, item.Quality.Failures))))
            .OrderBy(item => item.Slot < 2 ? item.Slot : 2)
            .ThenBy(item => item.Quality?.LastAt ?? default)
            .Take(backgroundBudget.Limit(BackgroundLimit)).Select(item => item.Id).ToArray();
        if (!mainDue && candidates.Length == 0) return;
        if (mainDue) lastHealthTick = now;
        var services = mainDue ? ServiceKeys().Select(key => ServiceLine(key, lines, excluded))
            .OfType<string>().Where(id => id != main).Distinct().ToArray() : [];
        var ids = mainDue ? candidates.Prepend(main).Concat(services).Distinct().ToArray() : candidates;
        var samples = await Task.WhenAll(ids.Select(async id =>
            (Id: id, Delay: await RouteDelayAsync(current, id, token).ConfigureAwait(false)))).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        foreach (var sample in samples)
        {
            RecordRoute(sample.Id, sample.Delay, now);
            if (sample.Id != main && !ReduceProbes) backgroundBudget.Observe(sample.Delay is > 0 and < 1500, BackgroundLimit);
        }
        var warm = standbyIds.Where(id => routeQuality.GetValueOrDefault(id)?.Ready(now) == true && Recovered(id, now))
            .Take(2).Select(SignatureOf).ToArray();
        if (warm.Length > 0 && !standbySignatures.SetEquals(warm)) { standbySignatures.Clear(); standbySignatures.UnionWith(warm); exitDirty = true; }
        if (mainDue) await MaintainServicesAsync(current, now, token).ConfigureAwait(false);
        if (!routeQuality.TryGetValue(main, out var health)) return;
        if (routePaused && health.ConsecutiveSuccesses >= StrategyNumber("RecoverySuccesses"))
        {
            await SwitchVerifiedAsync(current, main, now, token).ConfigureAwait(false);
            return;
        }
        if (pinned is not null || StrategyMode == "manual") { Publish(); return; }
        bool Available(string id) => Recovered(id, now);
        if (mainDue && health.Failed(now, StrategyNumber("FailoverFailures")))
        {
            if ((await ProbeRouteAsync(current, main, token).ConfigureAwait(false)).LastMs > 0) { Publish(); return; }
            foreach (var id in standbyIds.Where(Available)
                .Where(key => !routePaused || routeQuality.GetValueOrDefault(key)?.ConsecutiveSuccesses >= StrategyNumber("RecoverySuccesses"))
                .OrderByDescending(id => routeQuality.GetValueOrDefault(id)?.Ready(now) == true).Take(2))
            {
                var standby = await ProbeRouteAsync(current, id, token).ConfigureAwait(false);
                if (standby.LastMs <= 0) continue;
                await SwitchVerifiedAsync(current, id, now, token).ConfigureAwait(false);
                if (active == id)
                {
                    failoverFrom = main;
                    failoverAt = now;
                    failoverRounds = health.ConfirmedFailures;
                    Quarantine(main, now);
                    failedPrimaries.Add(main);
                    if (preferredBackup == id) preferredBackup = main;
                    if (secondaryBackup == id) secondaryBackup = main;
                    SaveAndPublish();
                }
                return;
            }
            if (!routePaused && StrategyBool("StopOnExhaustion"))
            {
                await current.SelectLineAsync("REJECT", token).ConfigureAwait(false);
                routePaused = true;
            }
        }
        else if (health.Ready(now) && !routePaused && StrategyMode is "performance" or "speed" or "latency" &&
                 routePolicy.CanOptimize(now))
        {
            ranking.Strategy = (StrategyMode, StrategyNumber("OrdinarySeconds"));
            var origin = RankLine(main, now);
            var winner = BackupOrder().Where(key => Available(key) && !failedPrimaries.Contains(key) &&
                    routeQuality.GetValueOrDefault(key)?.Ready(now) == true)
                .Select(key => (Id: key, Gain: ranking.Gain(origin, RankLine(key, now), now)))
                .Where(item => item.Gain.HasValue)
                .OrderByDescending(item => item.Id == challenger).ThenByDescending(item => item.Gain)
                .ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
            challenger = winner.Id;
            if (challenger is null) routePolicy.ResetImprovement();
            else if (routePolicy.Improved(health, routeQuality[challenger], now))
            {
                var id = challenger;
                challenger = null;
                routePolicy.ResetImprovement();
                var verified = await ProbeRouteAsync(current, id, token).ConfigureAwait(false);
                if (verified.LastMs > 0 && ranking.Gain(origin, RankLine(id, DateTime.UtcNow), DateTime.UtcNow).HasValue)
                    await SwitchVerifiedAsync(current, id, DateTime.UtcNow, token).ConfigureAwait(false);
            }
        }
        Publish();
    }

    private Engine.Line RankLine(string id, DateTime now, StabilityRecord? track = null)
    {
        var download = lastDownloads.GetValueOrDefault(id);
        var speed = download is not null && !download.Result.LowConfidence && now - download.At <= SpeedMeasurement.SpeedFreshness
            ? download.Result.Speed : null;
        return new Engine.Line(routeQuality[id], track ?? JournalOf(id), speed);
    }

    private Uri MeasurementTarget => strategy["TestUrl"]!.GetValue<string>() is { Length: > 0 } custom ? new Uri(custom) : target;

    private async Task<int> MeasureDelayAsync(CoreDelayClient client, string id, CancellationToken token, CoreProcess? process = null)
    {
        var primary = MeasurementTarget;
        var alternate = strategy["AlternateUrl"]!.GetValue<string>();
        if (alternate.Length == 0 && strategy["TestUrl"]!.GetValue<string>().Length == 0 && allowMaintenance)
            alternate = "https://cp.cloudflare.com/generate_204";
        try { return await client.MeasureAsync(id, primary, token).ConfigureAwait(false); }
        catch (ProbeFailedException)
        {
            token.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(alternate, UriKind.Absolute, out var fallback) ||
                fallback.IdnHost.Equals(primary.IdnHost, StringComparison.OrdinalIgnoreCase)) throw;
            return await new CoreDelayClient((process ?? core!).Control, StrategyNumber("MainTimeoutSeconds") * 1000).MeasureAsync(id, fallback, token).ConfigureAwait(false);
        }
    }

    private async Task<int> RouteDelayAsync(CoreProcess current, string id, CancellationToken token)
    {
        var client = new CoreDelayClient(current.Control, (id == active ? StrategyNumber("MainTimeoutSeconds") : probeTimeout) * 1000);
        try { return await MeasureDelayAsync(client, id, token, current).ConfigureAwait(false); }
        catch (ProbeFailedException) { return 0; }
    }

    private Quality RecordRoute(string id, int delay, DateTime now)
    {
        if (!routeQuality.TryGetValue(id, out var quality)) routeQuality[id] = quality = new Quality();
        quality.Add(delay, now, confirmed: true);
        if (delay > 0) missed.Clear();
        else if (missed.Count < 3) missed.Add(SignatureOf(id));
        var record = JournalOf(id);
        record.Sample(delay, now);
        if (record.LastFailure != default && Recovered(id, now)) record.LastFailure = default;
        var hour = new DateTimeOffset(now).ToUnixTimeSeconds() / 3600;
        SampleQuality("", "", hour, delay);
        if (LineOf(id) is { } line)
            SampleQuality(line.Identity, line.Name, hour, delay);
        exitDirty = true;
        delays[id] = delay == 0 ? null : delay;
        return quality;
    }

    private async Task<Quality> ProbeRouteAsync(CoreProcess current, string id, CancellationToken token)
    {
        var delay = await RouteDelayAsync(current, id, token).ConfigureAwait(false);
        return RecordRoute(id, delay, DateTime.UtcNow);
    }

    private async Task SwitchVerifiedAsync(CoreProcess current, string id, DateTime now, CancellationToken token)
    {
        try
        {
            await current.SelectLineAsync(id, token).ConfigureAwait(false);
            active = id;
            routePaused = false;
            routePolicy.Selected(now, StrategyNumber("ProtectionMinutes"));
            SaveAndPublish("已验证并切换主线路。");
        }
        catch (HttpRequestException) { selectorUncertain = true; Publish("内核未确认线路切换。"); }
    }

    private JsonObject SaveRouting(Line[] nodes) => new()
    {
        ["googleLine"] = serviceSelections.GetValueOrDefault("GOOGLE") ?? ServiceLine("GOOGLE", nodes, excluded),
        ["aiLine"] = serviceSelections.GetValueOrDefault("AI") ?? ServiceLine("AI", nodes, excluded),
        ["failedPrimaries"] = JsonNodes.FromStrings(failedPrimaries),
        ["standbys"] = JsonNodes.FromStrings(standbySignatures), ["missing1"] = missing1, ["missing2"] = missing2,
        ["failedGoogle"] = JsonNodes.FromStrings(serviceFailed["GOOGLE"]), ["failedAI"] = JsonNodes.FromStrings(serviceFailed["AI"]),
        ["standbyGoogle"] = JsonNodes.FromStrings(serviceStandbys["GOOGLE"]), ["standbyAI"] = JsonNodes.FromStrings(serviceStandbys["AI"]),
        ["strategy"] = strategy.DeepClone(), ["preferred"] = preferredBackup, ["secondary"] = secondaryBackup
    };

    private void RestoreServiceSelections(JsonObject saved)
    {
        serviceSelections.Clear();
        if (saved["routing"] is not JsonObject routing || saved["traffic"] is not JsonObject filters) return;
        missing1 = routing["missing1"]?.ToString();
        missing2 = routing["missing2"]?.ToString();
        standbySignatures.Clear();
        standbySignatures.UnionWith(Strings(routing["standbys"]));
        foreach (var key in new[] { "GOOGLE", "AI" })
        {
            var suffix = key == "AI" ? key : "Google";
            serviceFailed[key].Clear();
            serviceFailed[key].UnionWith(Strings(routing["failed" + suffix]));
            serviceStandbys[key].Clear();
            serviceStandbys[key].UnionWith(Strings(routing["standby" + suffix]));
        }
        foreach (var key in new[] { "google", "ai" })
            if (filters[key]?.GetValue<string>() is { Length: > 0 } region &&
                routing[key + "Line"]?.GetValue<string>() is { Length: > 0 } id) serviceSelections[key.ToUpperInvariant()] = id;
    }

    private void RestoreRouting(JsonObject saved)
    {
        RestoreServiceSelections(saved);
        if (saved["routing"] is not JsonObject routing) return;
        using var document = JsonDocument.Parse(routing["strategy"]!.ToJsonString());
        strategy = ReadStrategy(document.RootElement);
        failedPrimaries.Clear();
        failedPrimaries.UnionWith(Strings(routing["failedPrimaries"]));
        preferredBackup = routing["preferred"]?.GetValue<string>();
        secondaryBackup = routing["secondary"]?.GetValue<string>();
    }
}
