using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private JsonObject? udpReport;
    private bool lookupBusy;

    // Only public addresses are compared; loopback, LAN and reserved ranges are dropped.
    private static string NormalizeExitAddress(string raw)
    {
        if (!IPAddress.TryParse(raw, out var ip)) return "";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return "";
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            if (bytes[0] is 0 or 10 or 127 or >= 224 ||
                bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254 ||
                bytes[0] == 100 && bytes[1] is >= 64 and <= 127 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
                bytes[0] == 198 && bytes[1] is 18 or 19) return "";
        }
        else if ((bytes[0] & 0xe0) != 0x20) return "";
        return ip.ToString();
    }

    private static async Task<string> PublicExitAsync(HttpClient client, bool v6, CancellationToken token)
    {
        try
        {
            var body = await client.GetStringAsync(v6 ? "https://api6.ipify.org/" : "https://api.ipify.org/", token).ConfigureAwait(false);
            var ip = NormalizeExitAddress(body.Trim());
            return ip.Contains(':') == v6 ? ip : "";
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException) { return ""; }
    }

    private static ExitObservation ParseLookup(string body, DateTime time)
    {
        using var document = JsonDocument.Parse(body);
        var data = document.RootElement;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !data.TryGetProperty("ip", out var raw) || raw.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("出口查询未返回可用信息");
        var address = ExitAddress(raw.GetString() ?? "");
        if (address is null || IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal)
            throw new InvalidDataException("出口查询未返回可用信息");
        data.TryGetProperty("connection", out var connection);
        string Text(string key) => connection.ValueKind == JsonValueKind.Object && connection.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        var asn = connection.ValueKind == JsonValueKind.Object && connection.TryGetProperty("asn", out var number) &&
            number.ValueKind == JsonValueKind.Number && number.TryGetInt64(out var id) && id > 0 ? "AS" + id : "";
        var region = data.TryGetProperty("country_code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() ?? "" : "";
        return new ExitObservation(time, address.ToString(), region, Text("isp"), asn);
    }

    private void SendLineReport(string id, int request, string? error)
    {
        var line = lines.FirstOrDefault(item => item.Id == id);
        if (line is null) return;
        var record = JournalOf(id);
        var now = DateTime.UtcNow;
        record.Refresh(now);
        var entries = new JsonArray();
        foreach (var exit in record.Exits)
            entries.Add((JsonNode)new JsonObject
            {
                ["time"] = exit.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), ["ip"] = exit.Ip,
                ["region"] = exit.Region, ["asn"] = exit.Asn, ["provider"] = exit.Provider
            });
        var until = record.LastFailure.AddMinutes(StrategyNumber("CooldownMinutes"));
        var cooldown = until > now
            ? (int)Math.Ceiling((until - now).TotalMinutes) : 0;
        var oldest = record.Exits.Count == 0 ? default : record.Exits[^1].At;
        Send(new JsonObject
        {
            ["kind"] = "lineReport", ["request"] = request, ["generation"] = generation, ["id"] = line.Id,
            ["error"] = error ?? "",
            ["score"] = record.Score is int score ? JsonValue.Create(score) : null,
            ["n"] = record.Attempts, ["good"] = record.Success, ["jitter"] = record.Jitter, ["mean"] = record.Mean,
            ["sites"] = record.Services, ["rate"] = record.SiteRate, ["observations"] = record.IpSamples,
            ["day"] = record.Changes.Count(item => item >= now.AddDays(-1)), ["week"] = record.Changes.Count,
            ["since"] = record.Exits.Count == 0 || record.LastSeen == default
                ? 0 : (int)Math.Max(0, (record.LastSeen - oldest).TotalMinutes),
            ["seen"] = record.LastSeen == default ? "" : record.LastSeen.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            ["entries"] = entries, ["cooldown"] = cooldown, ["recover"] = record.LastFailure == default ? 0 : record.RecoveredCount,
            ["required"] = record.LastFailure == default ? 0 : StrategyNumber("RecoverySuccesses")
        });
    }

    private async Task LookupExitAsync(JsonElement message)
    {
        var id = String(message, "id") ?? "";
        var request = Int(message, "request");
        if (core is not { } process || !lines.Any(line => line.Id == id && !excluded.Contains(id)))
        { SendLineReport(id, request, "请选择可用线路。"); return; }
        if (lookupBusy) { SendLineReport(id, request, "已有出口查询正在进行。"); return; }
        if (speedStop is not null || siteStop is not null) { SendLineReport(id, request, "请先结束测速或网站检测。"); return; }
        var revision = generation;
        lookupBusy = true;
        var error = "";
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            using var client = await process.OpenBenchmarkAsync(id, stop.Token).ConfigureAwait(false);
            client.MaxResponseContentBufferSize = 16384;
            var body = await client.GetStringAsync("https://ipwho.is/?fields=success,ip,country_code,connection", stop.Token).ConfigureAwait(false);
            var observation = ParseLookup(body, DateTime.UtcNow);
            if (disposed || revision != generation) return;
            if (JournalOf(id).Observe(observation)) exitDirty = true;
        }
        catch (Exception failure) when (failure is HttpRequestException or OperationCanceledException or IOException or
            JsonException or InvalidDataException or InvalidOperationException)
        {
            error = failure is InvalidDataException ? failure.Message : "查询失败，保留原记录。";
        }
        finally { lookupBusy = false; }
        if (disposed || revision != generation) return;
        SendLineReport(id, request, error);
        Publish();
    }

    // WebRTC addresses come from the page. The direct comparison is only reachable after the UI's
    // confirmation panel and needs this app's system proxy on with TUN off; no other traffic leaves.
    private async Task CheckUdpAsync(JsonElement message)
    {
        var key = String(message, "path") ?? "";
        udpReport = null;
        if (core is not { } process) throw new InvalidDataException("请先导入可用线路。");
        if (key != PathKey) throw new InvalidDataException("线路已变化，请重新检测");
        var addresses = ReadStrings(message, "addresses", 16)
            .Select(NormalizeExitAddress).Where(value => value.Length != 0).Distinct().ToArray();
        var direct = Bool(message, "direct");
        if (direct && (process.TunActive || !ownedSystemProxy))
            throw new InvalidDataException("仅在系统代理已开启且本程序 TUN 已关闭时支持直连对照。");
        var groups = addresses.Select(value => value.Contains(':')).Distinct().OrderBy(value => value).ToArray();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(7));
        if (speedStop is not null || siteStop is not null || active is null || routePaused)
            throw new InvalidDataException("请先确认主线路可用并结束测速或站点检测。");
        using var client = await process.OpenBenchmarkAsync(active, timeout.Token).ConfigureAwait(false);
        client.MaxResponseContentBufferSize = 256;
        using var raw = direct
            ? new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
            { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 256 }
            : null;
        var comparisons = await Task.WhenAll(groups.Select(async v6 =>
        {
            var reference = await PublicExitAsync(client, v6, timeout.Token).ConfigureAwait(false);
            var baseline = direct ? await PublicExitAsync(raw!, v6, timeout.Token).ConfigureAwait(false) : "";
            return (V6: v6, Reference: reference, Baseline: baseline);
        })).ConfigureAwait(false);
        if (disposed || key != PathKey) throw new InvalidDataException("检测期间线路发生变化，请重测");
        var rows = new JsonArray();
        foreach (var group in comparisons)
            rows.Add((JsonNode)new JsonObject
            {
                ["family"] = group.V6 ? "IPv6" : "IPv4",
                ["addresses"] = JsonNodes.FromStrings(addresses.Where(value => value.Contains(':') == group.V6)),
                ["reference"] = group.Reference, ["direct"] = group.Baseline
            });
        var places = new JsonObject();
        var database = CoreProcess.GeoPath(executable);
        if (File.Exists(database))
        {
            using var db = new MaxMind.Db.Reader(database);
            foreach (var ip in addresses.Concat(comparisons.SelectMany(row => new[] { row.Reference, row.Baseline })).Distinct())
            {
                if (!IPAddress.TryParse(ip, out var address)) continue;
                var details = db.Find<Dictionary<string, object>>(address);
                object? country = details?.GetValueOrDefault("country");
                if (country is IDictionary<string, object> fields) fields.TryGetValue("iso_code", out country);
                if (country is not string { Length: 2 } code) continue;
                try { places[ip] = new System.Globalization.RegionInfo(code).DisplayName + " · " + code; }
                catch (ArgumentException) { places[ip] = code; }
            }
        }
        udpReport = new JsonObject
        {
            ["key"] = key, ["comparisons"] = rows, ["direct"] = direct,
            ["places"] = places, ["time"] = DateTime.Now.ToString("HH:mm:ss")
        };
        Publish();
    }
}
