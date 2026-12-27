using System.Text.Json;
using System.Globalization;

internal sealed record SiteResult(string Host, string State, int Ms, int Code, SiteStages? Stages = null, SiteRoute? Route = null);
internal sealed record SiteSample(string Id, string Name, SiteResult Result);

static partial class SiteProbe
{
    internal static string Validate(string host)
    {
        if (host.Length is 0 or > 253 || host.Any(char.IsWhiteSpace) || !host.Contains('.') ||
            Uri.CheckHostName(host) != UriHostNameType.Dns || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请输入公网域名");
        return new IdnMapping().GetAscii(host).ToLowerInvariant();
    }

    internal static HttpRequestMessage Request(string host) => new(HttpMethod.Get, "https://" + host + "/")
    {
        Version = HttpVersion.Version11,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        Headers = { CacheControl = new() { NoStore = true, NoCache = true } }
    };
    internal static string Status(int code) => code switch
    {
        >= 200 and < 300 => "已响应",
        >= 300 and < 400 => "跳转",
        401 => "需登录",
        403 => "访问受限",
        429 => "限流",
        >= 500 => "服务异常",
        _ => "HTTP " + code
    };
    internal static string Policy(IEnumerable<string> rules, string host, string process)
    {
        // Use the compiled order. IP/GEOIP rules cannot run on a hostname without potentially leaking DNS.
        foreach (var rule in rules)
        {
            var parts = rule.Split(',');
            if (parts[0] == "MATCH") return parts[1];
            if (parts[0] == "DOMAIN-KEYWORD" && host.Contains(parts[1], StringComparison.OrdinalIgnoreCase) ||
               parts[0] == "DOMAIN" && host == parts[1] ||
               parts[0] == "DOMAIN-SUFFIX" && (host == parts[1] || host.EndsWith("." + parts[1], StringComparison.Ordinal)) ||
               parts[0] == "PROCESS-NAME" && parts[1].Equals(process, StringComparison.OrdinalIgnoreCase)) return parts[2];
        }
        return "REJECT";
    }

    internal static string? Recommend(IEnumerable<SiteSample> samples) =>
     samples.GroupBy(x => x.Id).Where(group => group.Count() == 2 && group.All(x =>
      x.Result.Route?.Id == x.Id && x.Result.Code is >= 200 and < 400 && x.Result.Ms > 0))
      .OrderByDescending(group => group.Count(x => x.Result.Code < 300))
      .ThenBy(group => group.Average(x => x.Result.Ms)).ThenBy(group => group.Key, StringComparer.Ordinal)
      .FirstOrDefault()?.Key;

    internal static SiteRoute? Match(JsonElement root, string host, int source, int listener, Dictionary<string, string> names)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("connections", out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
        SiteRoute? match = null;
        foreach (var item in rows.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("metadata", out var md) || md.ValueKind != JsonValueKind.Object) continue;
            string Field(string key) => md.TryGetProperty(key, out var field) ? field.ToString() : "";
            if (Field("host") != host || Field("network") != "tcp" || Field("sourceIP") != "127.0.0.1" ||
                Field("sourcePort") != source.ToString(CultureInfo.InvariantCulture) ||
                Field("inboundPort") != listener.ToString(CultureInfo.InvariantCulture) || Field("destinationPort") != "443") continue;
            if (match is not null || !item.TryGetProperty("id", out var id) || !Guid.TryParseExact(id.ToString(), "D", out _) ||
                !item.TryGetProperty("chains", out var chain) || chain.ValueKind != JsonValueKind.Array) return null;
            var hops = chain.EnumerateArray().Select(hop => hop.ToString()).ToArray();
            var selected = hops.FirstOrDefault(names.ContainsKey);
            if (selected is null) return null;
            match = new SiteRoute(selected, names[selected], string.Join(" → ", hops.Select(hop => names.GetValueOrDefault(hop, hop))));
        }
        return match;
    }
}
