using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private const int ExitHistoryLimit = 60;
    private const string MainExitHost = "www.cloudflare.com";
    private static readonly string[] HealthHosts = ["claude.ai", "api.anthropic.com"];
    private static readonly string[] HealthFullHosts = ["status.claude.com", "chatgpt.com"];

    private int healthSeconds;
    private bool healthReference, healthRunning, healthNoticeSent;
    private DateTime healthAt, healthFullAt, healthDue, nextHealthNotice;
    private readonly ExitBook exitBook = new() { Limit = ExitHistoryLimit };
    private readonly Dictionary<string, ExitProbe> healthSamples = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Ip, DateTime Start, int Count)> healthStreaks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> healthAlerts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StabilityRecord> exitJournal = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> exitSampled = new(StringComparer.Ordinal);

    private bool Connected => ownedSystemProxy || core?.TunActive == true;

    private static HttpClient ExitClient(int port, int limit) => new(new SocketsHttpHandler
    {
        Proxy = new WebProxy("http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        UseProxy = true, UseCookies = false, AllowAutoRedirect = false, MaxResponseDrainSize = 0
    })
    { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = limit };

    private static ExitProbe ParseExitProbe(string host, int code, int ms, string body)
    {
        var state = code switch
        {
            403 => "访问受限", 429 => "请求受限", >= 500 => "服务端错误",
            >= 300 and < 400 => "发生重定向", >= 400 => "HTTP " + code, _ => "已响应"
        };
        if (code == 200 && host == "status.claude.com")
        {
            try
            {
                using var data = JsonDocument.Parse(body);
                if (data.RootElement.TryGetProperty("status", out var status) && status.TryGetProperty("indicator", out var indicator))
                    state = indicator.GetString() switch
                    {
                        "none" => "官方正常", "minor" => "部分异常", "major" => "重大故障",
                        "critical" => "严重故障", "maintenance" => "维护中", _ => "状态未知"
                    };
                else state = "状态未知";
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { state = "状态未知"; }
        }
        if (code == 200 && host is "claude.ai" or "api.anthropic.com" or "chatgpt.com" or MainExitHost)
        {
            var lines = body.Split('\n', StringSplitOptions.TrimEntries);
            string Field(string key) => lines.FirstOrDefault(item => item.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..] ?? "";
            var region = Field("loc");
            if (Field("h") == host && IPAddress.TryParse(Field("ip"), out var address) && !IPAddress.IsLoopback(address) &&
                !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any) && !address.IsIPv6LinkLocal)
                return new ExitProbe(host, "已观测", ms, address.ToString(), Regex.IsMatch(region, "^[A-Z]{2}$") ? region : "");
            state = "未返回出口";
        }
        return new ExitProbe(host, state, ms);
    }

    // Public diagnostic paths only: no credentials, no login and no redirects.
    private static async Task<ExitProbe> ReadExitProbeAsync(HttpClient client, string host, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var path = host switch
            {
                "status.claude.com" => "/api/v2/status.json", "www.google.com" => "/generate_204",
                "gemini.google.com" => "/", _ => "/cdn-cgi/trace"
            };
            using var request = new HttpRequestMessage(host == "gemini.google.com" ? HttpMethod.Head : HttpMethod.Get, "https://" + host + path);
            request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            var body = "";
            if (response.StatusCode == HttpStatusCode.OK && request.Method == HttpMethod.Get && host != "www.google.com")
            {
                using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var buffer = new byte[16384];
                var read = 0;
                while (read < buffer.Length)
                {
                    var count = await stream.ReadAsync(buffer.AsMemory(read), token).ConfigureAwait(false);
                    if (count == 0) break;
                    read += count;
                }
                if (read < buffer.Length) body = Encoding.UTF8.GetString(buffer, 0, read);
            }
            return ParseExitProbe(host, (int)response.StatusCode, (int)clock.ElapsedMilliseconds, body);
        }
        catch (OperationCanceledException) { return new ExitProbe(host, "超时", 0); }
        catch (Exception error) when (error is IOException or HttpRequestException) { return new ExitProbe(host, "连接失败", 0); }
    }

    // Nodes are keyed by their configuration, not by the imported id, so a re-import keeps history.
    private string SignatureOf(string id)
    {
        var line = LineOf(id);
        if (line is null) return "id:" + id;
        return line.Identity;
    }

    private static string NodeSignature(string type, Dictionary<string, object> config)
    {
        var node = JsonNodes.FromMap(config);
        node.Remove("name");
        node["type"] = type.ToLowerInvariant();
        if (node["server"] is { } raw)
        {
            var host = raw.ToString().Trim().TrimEnd('.');
            if (IPAddress.TryParse(host, out var address)) node["server"] = address.ToString();
            else
            {
                try { node["server"] = new System.Globalization.IdnMapping().GetAscii(host).ToLowerInvariant(); }
                catch (ArgumentException) { node["server"] = host.ToLowerInvariant(); }
            }
        }
        if (int.TryParse(node["port"]?.ToString(), out var port)) node["port"] = port;
        if (type is "vmess" or "vless" or "tuic" && Guid.TryParseExact(node["uuid"]?.ToString(), "D", out var uuid))
            node["uuid"] = uuid.ToString("D");
        if (type is "vmess" or "vless" or "socks5" or "http" && config.GetValueOrDefault("tls") is false) node.Remove("tls");
        if (node["network"]?.ToString() is "" or "tcp" or "raw") node.Remove("network");
        if (type == "hysteria2" && node["handshake-timeout"] is null) node["handshake-timeout"] = 10;
        if (type == "vless")
        {
            if (node["alterId"]?.ToString() == "0") node.Remove("alterId");
            if (node["cipher"]?.ToString() is "auto" or "none") node.Remove("cipher");
            if (node["encryption"]?.ToString() is "" or "none") node.Remove("encryption");
            if (node["flow"]?.ToString() == "") node.Remove("flow");
        }
        var canonical = OrderedNode(node)!.ToJsonString();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static JsonNode? OrderedNode(JsonNode? node, bool headers = false)
    {
        if (node is JsonArray array) return new JsonArray(array.Select(item => OrderedNode(item)).ToArray());
        if (node is not JsonObject obj) return node?.DeepClone();
        var fold = headers && obj.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == obj.Count;
        var result = new JsonObject();
        foreach (var pair in obj.OrderBy(p => p.Key, fold ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
            result[fold ? pair.Key.ToLowerInvariant() : pair.Key] = OrderedNode(pair.Value, pair.Key == "headers");
        return result;
    }

    private void MigrateExitKeys(IEnumerable<Line> restored)
    {
        foreach (var line in restored)
        {
            var old = JsonNodes.FromMap(line.Config);
            old.Remove("name");
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(line.Type + "|" + old.ToJsonString())), 0, 16);
            if (exitJournal.Remove(key, out var record)) exitJournal.TryAdd(line.Identity, record);
        }
    }

    private StabilityRecord JournalOf(string id)
    {
        var key = SignatureOf(id);
        if (!exitJournal.TryGetValue(key, out var record)) exitJournal[key] = record = new StabilityRecord();
        return record;
    }

    private string? RouteIdFor(string host)
    {
        if (routePaused) return null;
        return core?.SitePolicy(host) switch
        {
            MacRuleEngine.MainGroup => active,
            null or "REJECT" or "DIRECT" => null,
            var id => id
        };
    }

    private string RouteName(string? id) => id is null
        ? routePaused ? "主线已暂停" : "等待线路"
        : lines.FirstOrDefault(line => line.Id == id)?.Name ?? "主线路";

    // Manual speed tests and route probes already produced latency samples; reuse them instead of
    // starting new network work.
    private void CollectExitSamples(DateTime now)
    {
        foreach (var line in lines)
        {
            if (!lastDelay.TryGetValue(line.Id, out var reading)) continue;
            if (reading.Result.DelayMs is not { } delay || delay <= 0) continue;
            if (exitSampled.TryGetValue(line.Id, out var seen) && seen >= reading.At) continue;
            exitSampled[line.Id] = reading.At;
            JournalOf(line.Id).Sample((int)Math.Round(delay), reading.At > now ? now : reading.At);
        }
    }

    private async Task RunHealthAsync(bool full, CancellationToken token)
    {
        if (healthRunning || core is not { } process || active is null ||
            speedStop is not null || siteStop is not null) return;
        var key = PathKey;
        var revision = generation;
        healthRunning = true;
        string? notice = null;
        Publish();
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            using var client = ExitClient(process.ProxyPort, 16384);
            var hosts = full ? HealthHosts.Concat(HealthFullHosts).ToArray() : HealthHosts;
            var reads = hosts.Select(host => ReadExitProbeAsync(client, host, stop.Token)).ToList();
            // The reference check shares the current rules, so it never claims to be the target site.
            if (healthReference) reads.Add(ReadExitProbeAsync(client, MainExitHost, stop.Token));
            var results = await Task.WhenAll(reads).ConfigureAwait(false);
            if (disposed || key != PathKey || revision != generation) return;
            var now = DateTime.UtcNow;
            if (healthAt == default || now < healthAt || (now - healthAt).TotalSeconds > healthSeconds + 20 || !Connected)
            {
                healthStreaks.Clear();
                healthAlerts.Clear();
                healthNoticeSent = false;
            }
            healthAt = now;
            if (full) healthFullAt = now;
            var changed = false;
            foreach (var result in results)
            {
                healthSamples[result.Host] = result;
                if (result.Host is not ("claude.ai" or "api.anthropic.com" or MainExitHost)) continue;
                var route = RouteIdFor(result.Host);
                var kind = exitBook.Observe(result, RouteName(route), now, route ?? "");
                if (kind == "线路变化" || result.Ip.Length == 0) healthStreaks.Remove(result.Host);
                else if (healthStreaks.TryGetValue(result.Host, out var prior) && prior.Ip == result.Ip)
                    healthStreaks[result.Host] = (prior.Ip, prior.Start, prior.Count + 1);
                else healthStreaks[result.Host] = (result.Ip, now, 1);
                changed |= kind.Length != 0;
                if (result.Ip.Length == 0 || kind == "出口变化")
                    healthAlerts[result.Host] = healthAlerts.GetValueOrDefault(result.Host) + 1;
                else healthAlerts.Remove(result.Host);
            }
            if (healthAlerts.Count == 0) healthNoticeSent = false;
            if (notifyExit && !healthNoticeSent && healthAlerts.Values.Any(count => count >= 3) && now >= nextHealthNotice)
            {
                healthNoticeSent = true;
                nextHealthNotice = now.AddMinutes(15);
                notice = "服务出口连续变化或检测中断，请查看诊断记录。当前线路未切换。";
                if (windowHidden) DesktopNotice?.Invoke(notice);
            }
            if (changed) exitDirty = true;
        }
        finally
        {
            healthRunning = false;
            if (!disposed && healthSeconds > 0 && Connected) healthDue = DateTime.UtcNow.AddSeconds(healthSeconds);
            Publish(notice);
        }
    }

    private void SetHealthSettings(JsonElement message)
    {
        var seconds = Int(message, "seconds");
        if (seconds is not (0 or 15 or 30 or 60 or 120)) { Publish("出口监测设置无效。"); return; }
        var previous = (healthSeconds, healthReference);
        healthSeconds = seconds;
        healthReference = Bool(message, "reference");
        healthDue = default;
        if (seconds == 0)
        {
            healthSamples.Clear();
            healthStreaks.Clear();
            healthAlerts.Clear();
            healthNoticeSent = false;
            healthAt = default;
            healthFullAt = default;
        }
        SaveAndPublish(seconds == 0 ? "服务出口自动检测已关闭。" : "出口监测设置已保存。", () => (healthSeconds, healthReference) = previous);
    }

    private void ClearExitHistory()
    {
        exitBook.Events.Clear();
        exitBook.Changes.Clear();
        exitBook.Day = default;
        foreach (var record in exitJournal.Values) record.ResetExits();
        healthStreaks.Clear();
        healthAlerts.Clear();
        healthNoticeSent = false;
        ResetMainExit();
        exitDirty = true;
        SaveAndPublish("出口历史已清空。");
    }

    private JsonObject HealthState()
    {
        var valid = core is not null && healthAt != default && healthSamples.Count != 0;
        var results = new JsonArray();
        if (valid)
            foreach (var sample in healthSamples.Values)
                results.Add((JsonNode)new JsonObject
                {
                    ["Host"] = sample.Host, ["State"] = sample.State, ["Ms"] = sample.Ms,
                    ["Ip"] = sample.Ip, ["Region"] = sample.Region
                });
        var history = new JsonArray();
        foreach (var item in exitBook.Events)
            history.Add((JsonNode)new JsonObject
            {
                ["time"] = item.Time.ToLocalTime().ToString("MM-dd HH:mm:ss"), ["host"] = item.Host,
                ["previous"] = item.PreviousIp, ["previousRoute"] = item.PreviousRoute,
                ["ip"] = item.Ip, ["region"] = item.Region, ["route"] = item.Route, ["kind"] = item.Kind
            });
        string Span(string host)
        {
            if (!valid || !healthStreaks.TryGetValue(host, out var value)) return "";
            var span = healthAt - value.Start;
            return value.Count < 2 ? "本轮首次观测" : $"连续 {value.Count} 次相同 · {(int)span.TotalMinutes} 分 {span.Seconds} 秒";
        }
        var today = exitBook.Day == DateTime.UtcNow.Date;
        return new JsonObject
        {
            ["age"] = valid ? Math.Max(0, (int)(DateTime.UtcNow - healthAt).TotalSeconds) : -1,
            ["unstable"] = valid && healthAlerts.Values.Any(count => count >= 3),
            ["webSamples"] = valid ? healthStreaks.GetValueOrDefault("claude.ai").Count : 0,
            ["apiSamples"] = valid ? healthStreaks.GetValueOrDefault("api.anthropic.com").Count : 0,
            ["webRoute"] = RouteName(RouteIdFor("claude.ai")),
            ["apiRoute"] = RouteName(RouteIdFor("api.anthropic.com")),
            ["webSpan"] = Span("claude.ai"), ["apiSpan"] = Span("api.anthropic.com"),
            ["reference"] = healthReference, ["interval"] = healthSeconds,
            ["running"] = healthRunning, ["valid"] = valid,
            ["checkedAt"] = valid ? healthAt.ToLocalTime().ToString("HH:mm:ss") : "",
            ["fullAt"] = valid && healthFullAt != default ? healthFullAt.ToLocalTime().ToString("HH:mm:ss") : "",
            ["dns"] = diagnosis,
            ["results"] = results,
            ["refChanges"] = today ? exitBook.Changes.GetValueOrDefault(MainExitHost) : 0,
            ["webChanges"] = today ? exitBook.Changes.GetValueOrDefault("claude.ai") : 0,
            ["apiChanges"] = today ? exitBook.Changes.GetValueOrDefault("api.anthropic.com") : 0,
            ["history"] = history
        };
    }
}
