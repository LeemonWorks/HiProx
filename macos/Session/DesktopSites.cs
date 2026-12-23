using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private string[] siteHosts = SiteProbe.Catalog.Keys.ToArray();
    private string[] sitePins = [];
    private int siteInterval = 30, siteTimeout = 6;
    private DateTime siteNext;
    private CancellationTokenSource? siteStop;
    private Task? siteJob;
    private string? siteMode, siteSingle;
    private readonly Dictionary<string, (JsonObject Result, DateTime At)> siteSamples = new();
    private readonly Dictionary<string, (JsonObject Result, DateTime At)> directSamples = new();
    private readonly Dictionary<string, JsonObject> comparisons = new();

    private static bool ValidSiteHost(string value) =>
        value.Length is > 0 and <= 253 && !value.Any(char.IsWhiteSpace) &&
        !value.Contains('/') && !value.Contains('@') && Uri.CheckHostName(value) == UriHostNameType.Dns &&
        !value.Equals("localhost", StringComparison.OrdinalIgnoreCase);

    private static string[] ReadStrings(JsonElement message, string key, int maximum) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty(key, out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()!).Distinct().Take(maximum).ToArray()
            : [];

    private void SiteCommand(string op, JsonElement message)
    {
        lock (sync)
        {
            if (op == "siteCancel") { siteStop?.Cancel(); return; }
            if (op == "siteSettings")
            {
                var hosts = ReadStrings(message, "hosts", 40);
                var pins = ReadStrings(message, "pins", 40);
                var interval = Int(message, "seconds");
                var timeout = Int(message, "timeout");
                if (hosts.Any(host => !ValidSiteHost(host)) || pins.Any(pin => !hosts.Contains(pin)) ||
                    interval is not (0 or 15 or 30 or 60 or 120 or 300) || timeout is < 2 or > 30)
                { Publish("网站检测设置无效。"); return; }
                siteHosts = hosts;
                sitePins = pins;
                siteInterval = interval;
                siteTimeout = timeout;
                SaveAndPublish("网站检测设置已保存。");
                return;
            }
            if (speedStop is not null || siteStop is not null || core is not { } current || active is not { } primary || routePaused)
            { Publish("请先结束测速，或确认主线路可用。"); return; }
            var host = message.ValueKind == JsonValueKind.Object ? String(message, "host") : null;
            var direct = op == "siteDirect";
            var compare = op == "siteCompare";
            if (direct && !Bool(message, "confirmed")) return;
            if (direct && current.TunActive) { Publish("TUN 运行中，无法进行直连对照。"); return; }
            if ((direct || compare) && host is null || host is not null && !siteHosts.Contains(host)) return;
            var ids = compare ? ReadStrings(message, "ids", 4).Where(id => lines.Any(line => line.Id == id)).ToArray() : [primary];
            if (compare && ids.Length < 2) return;
            var targets = host is null ? siteHosts.ToArray() : [host];
            if (targets.Length == 0) return;
            siteMode = compare ? "compare" : direct ? "direct" : "proxy";
            siteSingle = host;
            siteStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            siteJob = RunSitesAsync(current, ids, targets, direct, compare, siteStop);
        }
    }

    private async Task RunSitesAsync(CoreProcess core, string[] ids, string[] hosts, bool direct, bool compare, CancellationTokenSource stop)
    {
        var token = stop.Token;
        try
        {
            foreach (var host in hosts)
            {
                var results = new JsonArray();
                foreach (var id in ids)
                {
                    token.ThrowIfCancellationRequested();
                    JsonObject response;
                    var policy = MacRuleEngine.Preview(userRules, EnabledRemoteRules(), host, "", routingMode);
                    if (!direct && policy.Result.Contains("拦截", StringComparison.Ordinal))
                        response = new JsonObject { ["State"] = "规则拦截" };
                    else if (!direct && policy.Result.Contains("直连", StringComparison.Ordinal))
                        response = new JsonObject { ["State"] = "已跳过直连规则" };
                    else
                    {
                        using var http = direct
                            ? new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
                            : await core.OpenBenchmarkAsync(id, token).ConfigureAwait(false);
                        response = await SiteRequestAsync(http, host, token).ConfigureAwait(false);
                        if (compare)
                        {
                            var name = lines.FirstOrDefault(line => line.Id == id)?.Name ?? id;
                            results.Add((JsonNode)new JsonObject { ["Id"] = id, ["Name"] = name, ["Result"] = response.DeepClone() });
                            response = await SiteRequestAsync(http, host, token).ConfigureAwait(false);
                        }
                    }
                    lock (sync)
                    {
                        if (!direct)
                        {
                            JournalOf(id).Service(response["Code"]?.GetValue<int>() is >= 200 and < 400, DateTime.UtcNow);
                            exitDirty = true;
                        }
                        if (compare)
                            results.Add((JsonNode)new JsonObject { ["Id"] = id, ["Name"] = lines.FirstOrDefault(line => line.Id == id)?.Name ?? id, ["Result"] = response });
                        else
                            (direct ? directSamples : siteSamples)[host] = (response, DateTime.UtcNow);
                    }
                }
                if (compare)
                    lock (sync) comparisons[host] = new JsonObject { ["At"] = JsonValue.Create(DateTime.UtcNow), ["Samples"] = results };
                Publish();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (HttpRequestException) { Publish("网站检测通道未就绪。"); }
        finally
        {
            lock (sync)
            {
                siteStop = null;
                stop.Dispose();
                Publish();
            }
        }
    }

    private async Task<JsonObject> SiteRequestAsync(HttpClient http, string host, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(siteTimeout));
        var elapsed = Stopwatch.StartNew();
        try
        {
            using var response = await http.GetAsync(new UriBuilder("https", host).Uri,
                HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return new JsonObject { ["Code"] = code, ["State"] = code < 300 ? "可用" : code < 400 ? "跳转" : "已收到响应",
                ["Ms"] = Math.Max(1, elapsed.ElapsedMilliseconds) };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new JsonObject { ["State"] = "超时" }; }
        catch (HttpRequestException) { return new JsonObject { ["State"] = "连接失败" }; }
    }

    private JsonObject SiteState()
    {
        var hosts = sitePins.Concat(siteHosts).Concat(SiteProbe.Catalog.Keys).Concat(SiteProbe.Presets.Keys).Distinct();
        var sites = new JsonArray();
        foreach (var host in hosts)
        {
            var name = SiteProbe.Catalog.GetValueOrDefault(host) ?? SiteProbe.Presets.GetValueOrDefault(host).Name ?? host;
            var row = new JsonObject { ["host"] = host, ["name"] = name, ["selected"] = siteHosts.Contains(host), ["pinned"] = sitePins.Contains(host) };
            if (siteSamples.TryGetValue(host, out var probe))
            {
                row["result"] = probe.Result.DeepClone();
                row["time"] = JsonValue.Create(probe.At);
                row["age"] = (int)(DateTime.UtcNow - probe.At).TotalSeconds;
            }
            if (directSamples.TryGetValue(host, out var direct))
            {
                row["direct"] = direct.Result.DeepClone();
                row["directTime"] = JsonValue.Create(direct.At);
            }
            if (comparisons.TryGetValue(host, out var comparison)) row["comparison"] = comparison.DeepClone();
            sites.Add((JsonNode)row);
        }
        var candidates = new JsonArray();
        foreach (var line in lines) candidates.Add((JsonNode)new JsonObject { ["id"] = line.Id, ["name"] = line.Name });
        return new JsonObject
        {
            ["ready"] = core is not null && active is not null && !routePaused, ["running"] = siteStop is not null,
            ["directReady"] = core?.TunActive != true, ["mode"] = siteMode, ["single"] = siteSingle,
            ["interval"] = siteInterval, ["sites"] = sites, ["candidates"] = candidates
        };
    }
}
