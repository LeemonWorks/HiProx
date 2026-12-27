using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private bool smartDns;
    private int dnsMinutes = 30;
    private string dnsSuffixes = "cn baidu.com qq.com taobao.com jd.com bilibili.com alipay.com";
    private string[] dnsCandidates = DnsProbe.Defaults.ToArray();
    private string[] dnsPicks = [];
    private DnsReading[] dnsReadings = [];
    private bool dnsVerified;
    private DateTime dnsChecked;
    private string diagnosis = "";
    private bool monitorVisible, monitorPaused, monitorFresh;
    private int monitorEpoch = 1;
    private DateTime monitorAt;
    private JsonArray connectionRows = new();
    private long monitorUp, monitorDown;
    private DateTime rateSampleAt;

    private async Task DiagnosticCommandAsync(string op, JsonElement message)
    {
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或网站检测。"); return; }
        importing = true;
        Publish();
        try
        {
            if (op == "smartDns")
            {
                await SetSmartDnsAsync(message).ConfigureAwait(false);
                return;
            }
            if (op == "diagnose") await RunHealthAsync(true, lifetime.Token).ConfigureAwait(false);
            if (core is not { } process) { diagnosis = "请先导入可用线路。"; return; }
            var report = new List<string>();
            foreach (var host in DnsProbe.Hosts)
            {
                try
                {
                    var result = await QueryDnsAsync(process, host, null, lifetime.Token).ConfigureAwait(false);
                    report.Add(host + " · " + (DnsAnswered(result) ? "内核 DNS 有应答" : "内核 DNS 未返回地址"));
                }
                catch (HttpRequestException) { report.Add(host + " · 内核查询失败"); }
            }
            if (op == "networkAudit" && active is { } line)
            {
                using var routed = await process.OpenBenchmarkAsync(line, lifetime.Token).ConfigureAwait(false);
                var probe = await SiteRequestAsync(routed, "github.com", lifetime.Token).ConfigureAwait(false);
                report.Add("当前主线路经代理访问 GitHub · " + probe["State"]!.GetValue<string>());
            }
            diagnosis = string.Join(Environment.NewLine, report);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException)
        { diagnosis = error is InvalidDataException ? error.Message : "诊断未能完成，当前线路设置保持原状。"; }
        finally { importing = false; Publish(); }
    }

    private async Task SetSmartDnsAsync(JsonElement message)
    {
        var enabled = Bool(message, "enabled");
        var before = (smartDns, dnsMinutes, dnsSuffixes, dnsCandidates, dnsPicks, dnsVerified, dnsChecked);
        var applied = false;
        try
        {
            if (enabled)
            {
                var minutes = Int(message, "minutes");
                var domestic = String(message, "domestic") ?? "";
                if (minutes is < 5 or > 1440 || domestic.Length > 2048 ||
                    !message.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array ||
                    candidates.GetArrayLength() != 3)
                    throw new InvalidDataException("请检查 DNS 分组和巡检周期。");
                var suffixes = domestic.Split([',', '，', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
                if (suffixes.Length == 0 || suffixes.Any(value => !ValidSiteHost(value)))
                    throw new InvalidDataException("国内域名后缀无效。");
                dnsCandidates = candidates.EnumerateArray().Select(value => value.GetString() ?? "").ToArray();
                var choices = new string[3];
                var samples = new List<DnsReading>();
                for (var group = 0; group < choices.Length; group++)
                {
                    var slot = group;
                    var results = await Task.WhenAll(DnsProbe.Servers(dnsCandidates[slot])
                        .Select(server => DnsProbe.Measure(slot, server, lifetime.Token))).ConfigureAwait(false);
                    samples.AddRange(results);
                    choices[slot] = results.Where(r => r.Error.Length == 0).OrderBy(r => r.Ms + r.Connect)
                        .FirstOrDefault()?.Server ?? throw new InvalidDataException(DnsProbe.Groups[slot] + "组没有通过验证的 DNS");
                }
                dnsReadings = samples.ToArray();
                dnsPicks = choices;
                dnsMinutes = minutes;
                dnsSuffixes = string.Join(' ', suffixes);
            }
            smartDns = enabled;
            if (core is { } current)
            {
                await current.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
                applied = true;
                if (enabled)
                {
                    var scopes = new[] { "direct", "default", "node" };
                    for (var i = 0; i < scopes.Length; i++)
                    {
                        var result = await QueryDnsAsync(current, DnsProbe.Hosts[i], scopes[i], lifetime.Token).ConfigureAwait(false);
                        if (!DnsAnswered(result)) throw new InvalidDataException("内核 DNS 复核未通过，已恢复原解析设置。");
                    }
                }
            }
            dnsVerified = enabled && applied;
            dnsChecked = DateTime.UtcNow;
            SaveProfile(sources, lines, active, pinned);
            diagnosis = enabled ? "智能 DNS 设置已保存。" : "已关闭智能 DNS。";
        }
        catch
        {
            (smartDns, dnsMinutes, dnsSuffixes, dnsCandidates, dnsPicks, dnsVerified, dnsChecked) = before;
            if (applied && core is not null)
                await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
            throw;
        }
    }

    private async Task VerifyNetworkPathAsync(CoreProcess current, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        if (current.TunActive || smartDns || StrategyDns("NodeDns").Length > 0)
        {
            var answer = await QueryDnsAsync(current, DnsProbe.Hosts[2], "node", timeout.Token).ConfigureAwait(false);
            if (!DnsAnswered(answer)) throw new IOException("节点 DNS 实时复核失败，检查解析器后重试。");
        }
        if (!current.TunActive) return;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false });
        var fallback = AlternateTarget();
        var targets = fallback is null ? new[] { MeasurementTarget } : new[] { MeasurementTarget, fallback };
        foreach (var url in targets)
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            probe.CancelAfter(TimeSpan.FromSeconds(StrategyNumber("MainTimeoutSeconds")));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, probe.Token).ConfigureAwait(false);
                if (result.StatusCode == HttpStatusCode.NoContent) return;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            { token.ThrowIfCancellationRequested(); }
        }
        throw new IOException("TUN 应用连通性复核失败，请检查 DNS 与路由。");
    }

    private static bool DnsAnswered(JsonObject result) => result["Answer"] is JsonArray { Count: > 0 };

    private static async Task<JsonObject> QueryDnsAsync(CoreProcess process, string host, string? group, CancellationToken token)
    {
        var path = "dns/query?type=A&name=" + Uri.EscapeDataString(host);
        if (group is not null) path += "&hiprox-resolver=" + Uri.EscapeDataString(group) + "&fresh=1";
        using var response = await process.Control.GetAsync(path, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))!.AsObject();
    }

    private void ConfigureSmartDns(JsonObject dns)
    {
        if (!smartDns || dnsPicks.Length != 3) return;
        var applied = dnsPicks.Select(DnsProbe.Format).ToArray();
        var policy = new JsonObject();
        foreach (var suffix in dnsSuffixes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) policy["+." + suffix] = applied[0];
        foreach (var suffix in new[] { "lan", "local", "localhost", "home.arpa", "in-addr.arpa", "ip6.arpa" }) policy["+." + suffix] = "system";
        dns["enhanced-mode"] ??= "redir-host";
        dns["cache-algorithm"] = "arc";
        dns["nameserver"] = JsonNodes.FromStrings([applied[1]]);
        dns["nameserver-policy"] = policy;
        dns["direct-nameserver"] = JsonNodes.FromStrings([applied[0]]);
        dns["direct-nameserver-follow-policy"] = true;
        dns["proxy-server-nameserver"] = JsonNodes.FromStrings([applied[2]]);
    }

    private JsonObject DnsState()
    {
        var readings = new JsonArray();
        foreach (var row in dnsReadings)
            readings.Add((JsonNode)new JsonObject
            {
                ["Group"] = row.Group, ["Server"] = row.Server, ["Ms"] = row.Ms, ["Connect"] = row.Connect,
                ["Error"] = row.Error, ["Rate"] = row.Error.Length == 0 ? 100 : 0,
                ["Failures"] = row.Error.Length == 0 ? 0 : 1, ["Score"] = row.Score, ["Jitter"] = row.Jitter
            });
        return new JsonObject
        {
            ["plan"] = new JsonObject { ["Enabled"] = smartDns, ["Minutes"] = dnsMinutes, ["Domestic"] = dnsSuffixes,
                ["Candidates"] = JsonNodes.FromStrings(dnsCandidates), ["Picks"] = JsonNodes.FromStrings(dnsPicks) },
            ["rows"] = readings, ["running"] = false, ["applied"] = smartDns && core is not null,
            ["verified"] = dnsVerified, ["status"] = diagnosis, ["time"] = dnsChecked == default ? "" : dnsChecked.ToLocalTime().ToString("HH:mm:ss")
        };
    }

    private async Task MonitorCommandAsync(string op, JsonElement message)
    {
        if (op == "monitorStats")
        {
            var days = Int(message, "days");
            if (days is not (1 or 7 or 30)) return;
            statsDays = days;
            statsKey = String(message, "key") ?? "";
            statsRequest = Int(message, "request");
            Publish();
            return;
        }
        if (op == "monitorView") monitorVisible = Bool(message, "active");
        if (op == "monitorPause") monitorPaused = Bool(message, "paused");
        if (op == "monitorRule")
        {
            var row = connectionRows.FirstOrDefault(item => item?["id"]?.GetValue<string>() == String(message, "id"));
            var type = String(message, "type");
            if (!monitorFresh || Int(message, "epoch") != monitorEpoch || row is null ||
                type is not ("DOMAIN" or "DOMAIN-SUFFIX" or "PROCESS-NAME"))
            { Publish("连接快照已经变化。"); return; }
            var rules = MacRuleEngine.Write(userRules);
            rules.Insert(0, new JsonObject { ["Type"] = type, ["Value"] = row[type == "PROCESS-NAME" ? "process" : "host"]?.ToString(),
                ["Action"] = String(message, "action"), ["Enabled"] = true });
            using var doc = JsonDocument.Parse(new JsonObject { ["rules"] = rules }.ToJsonString());
            await RuleCommandAsync("saveRules", doc.RootElement).ConfigureAwait(false);
            return;
        }
        if (op == "monitorClose")
        {
            var id = String(message, "id") ?? "";
            if (!monitorFresh || !Bool(message, "confirmed") || Int(message, "epoch") != monitorEpoch ||
                !connectionRows.Any(row => row?["id"]?.GetValue<string>() == id) || core is not { } current)
            { Publish("连接快照已经变化。"); return; }
            try
            {
                using var reply = await current.Control.DeleteAsync("connections/" + Uri.EscapeDataString(id), lifetime.Token).ConfigureAwait(false);
                reply.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException) { Publish("内核未确认连接已关闭。"); return; }
        }
        await RefreshMonitorAsync(lifetime.Token).ConfigureAwait(false);
        Publish();
    }

    private CoreProcess? monitorCore;
    private bool processDetails;
    private DateTime retryProcessDetails;
    private string processError = "";

    private async Task RefreshMonitorAsync(CancellationToken token)
    {
        if (core is not { } current) { monitorFresh = false; return; }
        if (monitorCore != current)
        {
            monitorCore = current;
            monitorEpoch++;
            monitorFresh = processDetails = false;
            connectionRows = new();
            monitorAt = retryProcessDetails = rateSampleAt = default;
            monitorUp = monitorDown = controlFailures = 0;
            processError = "";
        }
        var details = !windowHidden && monitorVisible && !monitorPaused;
        if (details != processDetails && DateTime.UtcNow >= retryProcessDetails)
        {
            try
            {
                using var body = new StringContent(new JsonObject { ["find-process-mode"] = details ? "always" : "strict" }.ToJsonString(),
                    System.Text.Encoding.UTF8, "application/json");
                using var patch = await current.Control.PatchAsync("configs", body, token).ConfigureAwait(false);
                patch.EnsureSuccessStatusCode();
                processDetails = details;
                processError = "";
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
            {
                processError = "进程查询模式切换失败。";
                retryProcessDetails = DateTime.UtcNow.AddSeconds(30);
            }
        }
        if (!details && !Connected) { controlFailures = 0; monitorFresh = false; return; }
        try
        {
            using var response = await current.Control.GetAsync(details ? "connections" : "connections?summary=1", token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))!.AsObject();
            controlFailures = 0;
            var next = new JsonArray();
            var previous = connectionRows.OfType<JsonObject>().ToDictionary(item => item["id"]!.ToString());
            var seconds = (DateTime.UtcNow - monitorAt).TotalSeconds;
            foreach (var row in (data["connections"]?.AsArray() ?? new JsonArray()).Take(1000))
            {
                if (row is not JsonObject item || item["id"] is null || item["metadata"] is not JsonObject info) continue;
                previous.TryGetValue(item["id"]!.ToString(), out var before);
                long? RateOf(string field, string key)
                {
                    if (seconds <= 0 || seconds > 90 || before?[key] is not { } old || item[field] is not { } value) return null;
                    long difference = value.GetValue<long>() - old.GetValue<long>();
                    return difference >= 0 ? (long)(difference / seconds) : null;
                }
                var chain = string.Join(" → ", (item["chains"]?.AsArray() ?? new JsonArray()).Select(part => part?.ToString()));
                next.Add((JsonNode)new JsonObject
                {
                    ["id"] = item["id"]!.DeepClone(), ["host"] = info["host"]?.ToString() ?? "",
                    ["ip"] = info["destinationIP"]?.ToString(), ["port"] = info["destinationPort"]?.ToString(),
                    ["network"] = info["network"]?.ToString() ?? "", ["inbound"] = info["type"]?.ToString(),
                    ["process"] = info["process"]?.ToString(), ["path"] = info["processPath"]?.ToString(),
                    ["line"] = chain, ["chain"] = chain, ["rule"] = item["rule"]?.ToString(), ["rulePayload"] = item["rulePayload"]?.ToString(),
                    ["up"] = item["upload"]?.DeepClone() ?? JsonValue.Create(0), ["down"] = item["download"]?.DeepClone() ?? JsonValue.Create(0),
                    ["upRate"] = RateOf("upload", "up"), ["downRate"] = RateOf("download", "down"),
                    ["start"] = item["start"]?.DeepClone()
                });
            }
            lock (sync)
            {
                var instant = DateTime.UtcNow;
                var elapsed = (instant - rateSampleAt).TotalSeconds;
                rateSampleAt = instant;
                if (details) { connectionRows = next; monitorAt = instant; }
                var previousUp = monitorUp;
                var previousDown = monitorDown;
                monitorUp = data["uploadTotal"]?.GetValue<long>() ?? 0;
                monitorDown = data["downloadTotal"]?.GetValue<long>() ?? 0;
                if (elapsed > 0 && elapsed < 90)
                {
                    rateDown = Math.Max(0, monitorDown - previousDown) / elapsed;
                    rateUp = Math.Max(0, monitorUp - previousUp) / elapsed;
                    if (rateDown + rateUp >= 512 * 1024) quietUntil = instant.AddSeconds(8);
                }
                var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600 * 3600;
                var last = trafficHistory.GetValueOrDefault(stamp);
                trafficHistory[stamp] = (last.Down + Math.Max(0, monitorDown - previousDown),
                    last.Up + Math.Max(0, monitorUp - previousUp));
                foreach (var expired in trafficHistory.Keys.Where(hour => hour < stamp - 30 * 86400).ToArray())
                    trafficHistory.Remove(expired);
                monitorFresh = details;
                if (details) monitorEpoch++;
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !token.IsCancellationRequested)
        {
            controlFailures++;
            monitorFresh = false;
        }
    }

    private int statsDays = 1, statsRequest;
    private string statsKey = "";
    private readonly Dictionary<long, (long Down, long Up)> trafficHistory = new();

    private JsonArray TrafficHistory()
    {
        var rows = new JsonArray();
        foreach (var (hour, traffic) in trafficHistory)
            rows.Add((JsonNode)new JsonArray(JsonValue.Create(hour), JsonValue.Create(traffic.Down), JsonValue.Create(traffic.Up)));
        return rows;
    }

    private JsonObject MonitorState() => new()
    {
        ["available"] = core is { Dead: false }, ["processError"] = processError, ["fresh"] = monitorFresh, ["paused"] = monitorPaused, ["epoch"] = monitorEpoch,
        ["asOf"] = monitorAt == default ? null : JsonValue.Create(monitorAt), ["rows"] = connectionRows.DeepClone(),
        ["upTotal"] = monitorUp, ["downTotal"] = monitorDown, ["traffic"] = TrafficHistory(),
        ["stats"] = monitorVisible ? MonitorStats() : null
    };

    private JsonObject SaveDiagnostics() => new()
    {
        ["smartDns"] = smartDns, ["minutes"] = dnsMinutes, ["domestic"] = dnsSuffixes,
        ["candidates"] = JsonNodes.FromStrings(dnsCandidates), ["picks"] = JsonNodes.FromStrings(dnsPicks),
        ["sites"] = JsonNodes.FromStrings(siteHosts), ["pins"] = JsonNodes.FromStrings(sitePins),
        ["siteInterval"] = siteInterval, ["siteTimeout"] = siteTimeout
    };

    private void RestoreDiagnostics(JsonObject profile)
    {
        if (profile["diagnostics"] is not JsonObject saved) return;
        smartDns = saved["smartDns"]?.GetValue<bool>() ?? false;
        dnsMinutes = saved["minutes"]?.GetValue<int>() ?? 30;
        dnsSuffixes = saved["domestic"]?.GetValue<string>() ?? dnsSuffixes;
        dnsCandidates = Strings(saved["candidates"]);
        dnsPicks = Strings(saved["picks"]);
        siteHosts = Strings(saved["sites"]);
        sitePins = Strings(saved["pins"]);
        siteInterval = saved["siteInterval"]?.GetValue<int>() ?? 30;
        siteTimeout = saved["siteTimeout"]?.GetValue<int>() ?? 6;
    }

    private static string[] Strings(JsonNode? array) => array?.AsArray().Select(value => value!.GetValue<string>()).ToArray() ?? [];
}
