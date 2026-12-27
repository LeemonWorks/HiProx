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
    private string? siteMode, siteSingle, sitePath;
    private readonly HashSet<string> pendingSites = [];

    private bool EligibleSiteLine(Line line) => !excluded.Contains(line.Id) &&
        !line.IsNotice &&
        line.Type is "ss" or "ssr" or "vmess" or "vless" or "trojan" or "http" or "socks5" or "snell"
            or "anytls" or "hysteria" or "hysteria2" or "tuic";

    private void ResetSites()
    {
        siteStop?.Cancel();
        siteSamples.Clear();
        directSamples.Clear();
        comparisons.Clear();
        pendingSites.Clear();
        siteNext = default;
        sitePath = null;
    }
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
                var input = ReadStrings(message, "hosts", 33);
                if (input.Length > 32) { Publish("最多 32 个网站。"); return; }
                string[] hosts;
                try { hosts = input.Select(SiteProbe.Validate).Distinct().ToArray(); }
                catch (Exception e) when (e is InvalidDataException or ArgumentException) { Publish("请输入有效的公网域名。"); return; }
                var pins = ReadStrings(message, "pins", 40);
                var interval = Int(message, "seconds");
                var timeout = Int(message, "timeout");
                if (hosts.Any(host => !ValidSiteHost(host)) || pins.Any(pin => !hosts.Contains(pin)) ||
                    interval is not (0 or 15 or 30 or 60 or 120 or 300) || timeout is < 2 or > 30)
                { Publish("网站检测设置无效。"); return; }
                VaultSnapshotBeforeChange("settings");
                var previous = (siteHosts, sitePins, siteInterval, siteTimeout);
                siteHosts = hosts.OrderByDescending(pins.Contains).ToArray();
                sitePins = pins;
                siteInterval = interval;
                siteTimeout = timeout;
                try { SaveProfile(sources, lines, active, pinned); }
                catch (Exception error) when (IsProfileError(error))
                {
                    (siteHosts, sitePins, siteInterval, siteTimeout) = previous;
                    Publish("网站检测设置未能保存。");
                    return;
                }
                ResetSites();
                Publish("网站检测设置已保存。");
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
            if (host is not null && current.SitePolicy(host) == "REJECT")
            { Publish("网站已被规则拦截。"); return; }
            if (direct && !SiteProbe.DirectDomain(host!))
            { Publish("该域名不适合直接交给系统 DNS。"); return; }
            var ids = compare ? ReadStrings(message, "ids", 5) : [];
            if (compare && (ids.Length is < 2 or > 4 || message.GetProperty("ids").GetArrayLength() != ids.Length ||
                lines.Where(line => ids.Contains(line.Id) && EligibleSiteLine(line)).DistinctBy(line => line.Identity).Count() != ids.Length))
            { Publish("请选择 2–4 条不同且支持代理解析的线路。"); return; }
            var targets = host is null ? siteHosts.ToArray() : [host];
            if (targets.Length == 0) return;
            if (sitePath != PathKey) ResetSites();
            sitePath = PathKey;
            siteMode = compare ? "compare" : direct ? "direct" : "routed";
            siteSingle = host;
            if (!direct && !compare) pendingSites.UnionWith(targets);
            siteStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            siteJob = RunSitesAsync(current, primary, ids, targets, direct, compare, siteStop);
        }
    }

    private static JsonObject SiteJson(SiteResult result)
    {
        var stages = result.Stages;
        var route = result.Route;
        return new JsonObject
        {
            ["Host"] = result.Host, ["State"] = result.State, ["Code"] = result.Code, ["Ms"] = result.Ms,
            ["Stages"] = stages is null ? null : new JsonObject
            {
                ["DnsMs"] = JsonNodes.Value(stages.DnsMs), ["TcpMs"] = JsonNodes.Value(stages.TcpMs),
                ["ConnectMs"] = JsonNodes.Value(stages.ConnectMs), ["TlsMs"] = JsonNodes.Value(stages.TlsMs),
                ["HttpMs"] = JsonNodes.Value(stages.HttpMs), ["Failed"] = stages.Failed
            },
            ["Route"] = route is null ? null : new JsonObject { ["Id"] = route.Id, ["Name"] = route.Name, ["Chain"] = route.Chain }
        };
    }

    private async Task RunSitesAsync(CoreProcess current, string primary, string[] ids, string[] hosts, bool direct,
        bool compare, CancellationTokenSource stop)
    {
        var token = stop.Token;
        var path = PathKey;
        var names = lines.ToDictionary(line => line.Id, line => line.Name);
        bool Valid() => !token.IsCancellationRequested && current == core && path == PathKey;
        async Task<SiteRoute?> Observe(string host, int listener, int source, CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(350);
            try
            {
                using var data = JsonDocument.Parse(await current.Control.GetStringAsync("connections", deadline.Token).ConfigureAwait(false));
                return SiteProbe.Match(data.RootElement, host, source, listener, names);
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException)
            { return null; }
        }
        Task<SiteResult> Measure(string host, SiteProxy proxy) => SiteProbe.Measure(host, proxy, siteTimeout, token,
            (source, ct) => Observe(host, proxy.Port, source, ct)!);
        try
        {
            if (direct)
            {
                var result = await SiteProbe.Measure(hosts[0], null!, siteTimeout, token).ConfigureAwait(false);
                lock (sync) if (Valid()) directSamples[hosts[0]] = (SiteJson(result), DateTime.UtcNow);
                return;
            }
            if (compare)
            {
                var samples = new List<SiteSample>();
                var rows = new JsonArray();
                for (var round = 0; round < 2; round++)
                {
                    foreach (var id in ids)
                    {
                        token.ThrowIfCancellationRequested();
                        var proxy = await current.BindSiteAsync(id, token).ConfigureAwait(false);
                        var result = await Measure(hosts[0], proxy).ConfigureAwait(false);
                        samples.Add(new SiteSample(id, names[id], result));
                        rows.Add((JsonNode)new JsonObject { ["Id"] = id, ["Name"] = names[id], ["Result"] = SiteJson(result) });
                    }
                }
                lock (sync) if (Valid()) comparisons[hosts[0]] = new JsonObject
                {
                    ["At"] = JsonValue.Create(DateTime.UtcNow), ["Samples"] = rows, ["Recommended"] = SiteProbe.Recommend(samples)
                };
                return;
            }
            // Hosts on the same route can run concurrently. Drain each group before rebinding.
            foreach (var group in hosts.GroupBy(current.SitePolicy))
            {
                var id = group.Key == MacRuleEngine.MainGroup ? primary : group.Key;
                var blocked = id switch
                {
                    "DIRECT" => "已跳过直连规则", "REJECT" => "规则拦截",
                    _ => lines.Any(line => line.Id == id && EligibleSiteLine(line)) ? null : "线路不支持代理解析"
                };
                var proxy = blocked is null ? await current.BindSiteAsync(id, token).ConfigureAwait(false) : null;
                await Parallel.ForEachAsync(group, new ParallelOptions { MaxDegreeOfParallelism = ReduceProbes ? 1 : 5,
                    CancellationToken = token }, async (host, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var result = proxy is null ? new SiteResult(host, blocked!, 0, 0) : await Measure(host, proxy).ConfigureAwait(false);
                    lock (sync)
                    {
                        if (!Valid()) return;
                        if (result.Route is { } hit)
                        {
                            JournalOf(hit.Id).Service(result.Code is >= 200 and < 400, DateTime.UtcNow);
                            exitDirty = true;
                        }
                        siteSamples[host] = (SiteJson(result), DateTime.UtcNow);
                        pendingSites.Remove(host);
                        Publish();
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
        { Publish("网站检测通道未就绪。"); }
        finally
        {
            lock (sync)
            {
                siteStop = null;
                siteMode = siteSingle = null;
                pendingSites.Clear();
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
        if (sitePath is not null && sitePath != PathKey) ResetSites();
        var hosts = sitePins.Concat(siteHosts).Concat(SiteProbe.Catalog.Keys).Concat(SiteProbe.Presets.Keys).Distinct();
        var sites = new JsonArray();
        foreach (var host in hosts)
        {
            var name = SiteProbe.Catalog.GetValueOrDefault(host) ?? SiteProbe.Presets.GetValueOrDefault(host).Name ?? host;
            var row = new JsonObject { ["host"] = host, ["name"] = name, ["icon"] = SiteProbe.Presets.GetValueOrDefault(host).Icon, ["pending"] = pendingSites.Contains(host), ["selected"] = siteHosts.Contains(host), ["pinned"] = sitePins.Contains(host) };
            if (siteSamples.TryGetValue(host, out var probe))
            {
                row["result"] = probe.Result.DeepClone();
                row["time"] = probe.At.ToLocalTime().ToString("HH:mm:ss");
                row["age"] = (int)(DateTime.UtcNow - probe.At).TotalSeconds;
            }
            if (directSamples.TryGetValue(host, out var direct))
            {
                row["direct"] = direct.Result.DeepClone();
                row["directTime"] = direct.At.ToLocalTime().ToString("HH:mm:ss");
            }
            if (comparisons.TryGetValue(host, out var comparison)) row["comparison"] = comparison.DeepClone();
            sites.Add((JsonNode)row);
        }
        var candidates = new JsonArray();
        foreach (var line in lines.Where(EligibleSiteLine)) candidates.Add((JsonNode)new JsonObject { ["id"] = line.Id, ["name"] = line.Name });
        return new JsonObject
        {
            ["ready"] = core is not null && active is not null && !routePaused, ["running"] = siteStop is not null,
            ["directReady"] = core is not null && !core.TunActive && !routePaused, ["mode"] = siteMode, ["single"] = siteSingle,
            ["interval"] = siteInterval, ["sites"] = sites, ["candidates"] = candidates
        };
    }
}
