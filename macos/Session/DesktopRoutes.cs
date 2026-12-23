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
    private readonly Dictionary<string, DateTime> coolingRoutes = new(StringComparer.Ordinal);
    private readonly Policy routePolicy = new();
    private JsonObject strategy = NewStrategy();
    private string? preferredBackup, secondaryBackup;
    private bool routePaused;
    private DateTime lastHealthTick, nextRoutineProbe;
    private static JsonObject NewStrategy()
    {
        var settings = new JsonObject
        {
            ["Mode"] = "manual", ["SameRegion"] = false, ["StopOnExhaustion"] = false, ["DownloadMinutes"] = 0,
            ["TcpConcurrent"] = true, ["IPv6"] = true, ["TestUrl"] = "", ["AlternateUrl"] = "",
            ["Dns"] = "", ["NodeDns"] = "", ["TunStack"] = "mixed", ["Port"] = 0
        };
        foreach (var (name, value, _, _) in StrategyNumbers) settings[name] = value;
        return settings;
    }

    private string StrategyMode => strategy["Mode"]!.GetValue<string>();
    private int StrategyNumber(string key) => strategy[key]!.GetValue<int>();
    private bool StrategyBool(string key) => strategy[key]!.GetValue<bool>();

    private void StrategyCommand(JsonElement message, bool save)
    {
        string? error = null;
        if (save)
        {
            var previous = strategy;
            try
            {
                if (!message.TryGetProperty("strategy", out var value) || value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("缺少线路策略设置");
                strategy = ReadStrategy(value);
                strategy["Port"] = previous["Port"]!.DeepClone();
                VaultSnapshotBeforeChange("routing");
                SaveProfile(sources, lines, active, pinned);
                routePolicy.Selected(DateTime.UtcNow, StrategyNumber("ProtectionMinutes"));
                nextRoutineProbe = default;
                Publish("线路策略已保存。");
            }
            catch (InvalidDataException failure) { strategy = previous; error = failure.Message; }
            catch (Exception failure) when (IsProfileError(failure)) { strategy = previous; error = "线路策略未能保存。"; }
        }
        Send(new JsonObject
        {
            ["kind"] = "strategyReply", ["request"] = Int(message, "request"), ["error"] = error,
            ["saved"] = save && error is null, ["strategy"] = strategy.DeepClone(), ["online"] = core is not null
        });
    }

    private static JsonObject ReadStrategy(JsonElement value)
    {
        var settings = NewStrategy();
        var port = Int(value, "Port");
        if (port is >= 1024 and <= 65535) settings["Port"] = port;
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
        if (minutes >= 0)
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
                if (values.Length > 4 || values.Any(server => !IPAddress.TryParse(server, out _) && !ValidEndpoint(server, true)))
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

    private void ChangeBackup(JsonElement message, string op)
    {
        var id = String(message, "id");
        if (op is "backup" or "backup2" && (id == active || !lines.Any(line => line.Id == id)))
        {
            Publish("请选择当前主线以外的备用线路。");
            return;
        }
        if (op is "backup" or "clearBackup") preferredBackup = op == "backup" ? id : null;
        else secondaryBackup = op == "backup2" ? id : null;
        if (preferredBackup == secondaryBackup && id is not null)
        {
            if (op == "backup") secondaryBackup = null;
            else preferredBackup = null;
        }
        SaveAndPublish("备用线路设置已保存。");
    }

    private IEnumerable<string> BackupOrder() =>
        new[] { preferredBackup, secondaryBackup }.OfType<string>()
            .Concat(lines.OrderByDescending(line => routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0).Select(line => line.Id))
            .Where(id => id != active && !excluded.Contains(id) && lines.Any(line => line.Id == id &&
                (!traffic.Strict || traffic.Region.Length == 0 || line.Region == traffic.Region)))
            .Distinct(StringComparer.Ordinal);

    private async Task MaintainRoutesAsync(DateTime now, CancellationToken token)
    {
        if (core is not { } current || active is not { } main || speedStop is not null) return;
        if (lastHealthTick != default && now - lastHealthTick > TimeSpan.FromSeconds(70))
        {
            foreach (var quality in routeQuality.Values) quality.ResetFailureStreak();
            routePolicy.ResetImprovement();
        }
        lastHealthTick = now;
        var health = await ProbeRouteAsync(current, main, token).ConfigureAwait(false);
        if (routePaused && health.ConsecutiveSuccesses >= StrategyNumber("RecoverySuccesses"))
        {
            await SwitchVerifiedAsync(current, main, now, token).ConfigureAwait(false);
            return;
        }
        if (pinned is not null || StrategyMode == "manual") { Publish(); return; }
        var limit = StrategyNumber("FailoverFailures");
        if (health.Failed(DateTime.UtcNow, limit))
        {
            if (await ProbeRouteAsync(current, main, token).ConfigureAwait(false) is { LastMs: > 0 }) { Publish(); return; }
            foreach (var id in BackupOrder().Where(id => coolingRoutes.GetValueOrDefault(id) <= now).Take(2))
            {
                var standby = await ProbeRouteAsync(current, id, token).ConfigureAwait(false);
                if (standby.LastMs <= 0) continue;
                await SwitchVerifiedAsync(current, id, now, token).ConfigureAwait(false);
                coolingRoutes[main] = now.AddMinutes(StrategyNumber("CooldownMinutes"));
                return;
            }
            if (!routePaused && StrategyBool("StopOnExhaustion"))
            {
                try { await current.SelectLineAsync("REJECT", token).ConfigureAwait(false); routePaused = true; }
                catch (HttpRequestException) { Publish("内核未确认暂停失败线路。"); return; }
            }
        }
        else if (health.LastMs > 0 && !routePaused && StrategyMode is "performance" or "speed" or "latency" &&
            routePolicy.CanOptimize(now) && now >= nextRoutineProbe)
        {
            nextRoutineProbe = now.AddSeconds(StrategyNumber("Backup1Seconds"));
            var id = BackupOrder().FirstOrDefault(candidate => coolingRoutes.GetValueOrDefault(candidate) <= now);
            if (id is not null)
            {
                var candidate = await ProbeRouteAsync(current, id, token).ConfigureAwait(false);
                var better = candidate.LastMs > 0 && (StrategyMode switch
                {
                    "latency" => candidate.RecentLatency < health.RecentLatency * .8,
                    "speed" => BetterDownload(main, id),
                    _ => candidate.Score >= health.Score + 5
                });
                if (better && routePolicy.Improved(health, candidate, DateTime.UtcNow))
                    await SwitchVerifiedAsync(current, id, now, token).ConfigureAwait(false);
                else if (!better) routePolicy.ResetImprovement();
            }
        }
        Publish();
    }

    private bool BetterDownload(string main, string candidate)
    {
        if (!lastDownloads.TryGetValue(main, out var old) || !lastDownloads.TryGetValue(candidate, out var next) ||
            old.Result.LowConfidence || next.Result.LowConfidence ||
            DateTime.UtcNow - old.At > TimeSpan.FromHours(6) || DateTime.UtcNow - next.At > TimeSpan.FromHours(6) ||
            old.Result.Speed is not { } speed || next.Result.Speed is not { } improved) return false;
        return improved >= Math.Max(speed + .1, speed * 1.25);
    }

    private async Task<Quality> ProbeRouteAsync(CoreProcess current, string id, CancellationToken token)
    {
        if (!routeQuality.TryGetValue(id, out var quality)) routeQuality[id] = quality = new Quality();
        var delay = 0;
        var client = new CoreDelayClient(current.Control, (id == active ? StrategyNumber("MainTimeoutSeconds") : probeTimeout) * 1000);
        var configured = strategy["TestUrl"]!.GetValue<string>();
        var alternate = strategy["AlternateUrl"]!.GetValue<string>();
        foreach (var url in new[] { configured.Length == 0 ? target : new Uri(configured),
                    alternate.Length == 0 ? new Uri("https://cp.cloudflare.com/generate_204") : new Uri(alternate) }.Distinct())
        {
            try { delay = await client.MeasureAsync(id, url, token).ConfigureAwait(false); break; }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException or OperationCanceledException)
            { token.ThrowIfCancellationRequested(); }
        }
        quality.Add(delay, DateTime.UtcNow, confirmed: true);
        JournalOf(id).Sample(delay, DateTime.UtcNow);
        exitDirty = true;
        delays[id] = delay == 0 ? null : delay;
        return quality;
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
        catch (HttpRequestException) { Publish("内核未确认线路切换。"); }
    }

    private JsonObject SaveRouting() => new()
    {
        ["strategy"] = strategy.DeepClone(), ["preferred"] = preferredBackup, ["secondary"] = secondaryBackup
    };

    private void RestoreRouting(JsonObject saved)
    {
        if (saved["routing"] is not JsonObject routing) return;
        using var document = JsonDocument.Parse(routing["strategy"]!.ToJsonString());
        strategy = ReadStrategy(document.RootElement);
        preferredBackup = routing["preferred"]?.GetValue<string>();
        secondaryBackup = routing["secondary"]?.GetValue<string>();
    }
}
