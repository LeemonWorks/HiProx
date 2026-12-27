using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    // Only fields accepted by Windows Pref. Native snapshots retain the full Mac profile.
    private static readonly (string Mac, string Windows)[] PortableFields =
    [
        ("layout","LineView"), ("home","Ui.Layout"), ("theme","Ui.Theme"), ("language","Ui.Language"),
        ("autoRefresh","Auto"), ("preferences.networks","Ui.Networks"), ("preferences.parallel","Parallel"),
        ("preferences.timeout","TimeoutSeconds"), ("preferences.interval","Interval"), ("preferences.autoUpdates","CheckUpdates"),
        ("preferences.connect","Connect"), ("preferences.notify","NotifyExit"), ("preferences.warn","WarnUsage"),
        ("routing.strategy","Strategy"), ("traffic.region","Region"), ("traffic.google","Google"), ("traffic.ai","AI"),
        ("traffic.strict","Strict"), ("traffic.exclude","Exclude"), ("traffic.keywords","Keywords"),
        ("diagnostics.smartDns","SmartDns.Enabled"), ("diagnostics.minutes","SmartDns.Minutes"),
        ("diagnostics.domestic","SmartDns.Domestic"), ("diagnostics.candidates","SmartDns.Candidates"),
        ("diagnostics.picks","SmartDns.Picks"), ("diagnostics.sites","SiteHosts"), ("diagnostics.pins","SitePins"),
        ("diagnostics.siteInterval","SiteSeconds"), ("diagnostics.siteTimeout","Ui.WebTimeout"),
        ("speed.budget","SpeedBudgetMiB"), ("speed.daily","AutoBudgetMiB"), ("speed.source","DownloadSource"),
        ("speed.autoCandidates","AutoCandidates"), ("speed.custom","DownloadUrl"), ("speed.downloadColors","DownloadColors"),
        ("exits.period","Ui.ExitPeriod"), ("exits.monitor","MonitorSeconds"), ("exits.reference","ReferenceCheck"),
        ("rules.user","Rules")
    ];
    private static readonly string[] PortableAppearance =
        ["Color", "Density", "Quota", "Days", "Shortcut", "TrayRate", "History", "HideFull", "Mini", "Narrow", "Private"];
    private static readonly string[] DelayFields = ["ExcellentMs", "Fast", "Good", "Slow"];

    private static void CopyPortable(JsonObject mac, JsonObject windows, bool export)
    {
        void Copy(string local, string portable)
        {
            var a = local.Split('.');
            var b = portable.Split('.');
            var from = export ? mac : windows;
            var to = export ? windows : mac;
            if (!export) (a, b) = (b, a);
            JsonNode? value = from;
            foreach (var key in a) value = value?[key];
            if (value == null) return;
            for (int i = 0; i < b.Length - 1; i++) to = (to[b[i]] ??= new JsonObject()).AsObject();
            to[b[^1]] = value.DeepClone();
        }
        foreach (var (local, portable) in PortableFields) Copy(local, portable);
        foreach (var key in PortableAppearance) Copy("preferences.appearance." + key, "Ui." + key);
    }

    private static JsonArray ConvertRuleSets(JsonNode? input, bool export)
    {
        var sets = new JsonArray();
        foreach (var row in input?.AsArray() ?? [])
        {
            var result = new JsonObject();
            foreach (var key in new[] { "Id", "Name", "Url", "Action", "Enabled", "Updated", "Rules" })
            {
                var local = key.ToLowerInvariant();
                var value = row?[export ? local : key] ?? throw new VaultProblem("远程规则集缺少字段");
                result[export ? key : local] = key == "Id" ? JsonValue.Create(Guid.Parse(value.ToString()).ToString(export ? "D" : "N"))
                    : key == "Updated" ? JsonValue.Create(value.GetValue<DateTimeOffset>().UtcDateTime) : value.DeepClone();
            }
            sets.Add((JsonNode)result);
        }
        return sets;
    }

    internal static JsonObject ExportPortable(JsonObject mac)
    {
        var origins = new JsonArray();
        var remarks = new JsonObject();
        var favorites = new JsonArray();
        var selected = Strings(mac["favorites"]).ToHashSet();
        var signatures = new Dictionary<string, string>();
        var groups = mac["lines"]!.AsArray().Select(ReadLine).ToLookup(line => line.SourceKey);
        foreach (var item in mac["sources"]!.AsArray())
        {
            var source = ReadSource(item);
            var nodes = new JsonArray();
            foreach (var line in groups[source.Key])
            {
                var config = JsonNodes.FromMap(line.Config);
                config["name"] = line.Name;
                nodes.Add((JsonNode)config);
                signatures.Add(line.Id, line.Identity);
                var key = $"节点/{source.Name}/{line.Name}";
                if (line.Alias.Length != 0) remarks[key] = line.Alias;
                if (selected.Contains(line.Id)) favorites.Add((JsonNode)key);
            }
            var body = new JsonObject { ["proxies"] = nodes }.ToJsonString();
            if (nodes.Count == 0 || body.Length > 8_000_000 || signatures.Count > 3000)
                throw new VaultProblem("来源为空或超过 Windows 5.1.2 备份限制");
            origins.Add((JsonNode)new JsonObject
            {
                ["Name"] = source.Name, ["Url"] = source.Url, ["Body"] = body, ["Hours"] = source.Hours,
                ["Updated"] = JsonValue.Create(source.Updated ?? DateTime.MinValue), ["Remark"] = source.Remark,
                ["RemainingPercent"] = source.Percent, ["Expires"] = JsonValue.Create(source.Expiry),
                ["Usage"] = source.Usage, ["DetectedAgent"] = source.Agent, ["Request"] = OptionsJson(source.Options)
            });
        }
        string Sig(JsonNode? id) => signatures.GetValueOrDefault(id?.ToString() ?? "", "");
        var routing = mac["routing"];
        var selections = new JsonObject { ["MAIN"] = Sig(mac["active"]), ["GOOGLE"] = Sig(routing?["googleLine"]), ["AI"] = Sig(routing?["aiLine"]) };
        var failed = Strings(routing?["failedPrimaries"]).Where(signatures.ContainsKey).Select(id => signatures[id]);
        var mode = mac["rules"]?["mode"]?.ToString();
        var ui = new JsonObject { ["LayoutChosen"] = mac["home"] is { } home && home.ToString() != "route sites mode health" };
        var windows = new JsonObject
        {
            ["Sources"] = origins, ["Ui"] = ui, ["Favorites"] = favorites, ["NodeRemarks"] = remarks,
            ["Last"] = Sig(mac["active"]), ["ManualPrimary"] = Sig(mac["pinned"]), ["Selections"] = selections,
            ["Backup"] = Sig(routing?["preferred"]), ["Backup2"] = Sig(routing?["secondary"]),
            ["FailedPrimaries"] = new JsonObject { ["MAIN"] = JsonNodes.FromStrings(failed) },
            ["DirectMode"] = mode == MacRuleEngine.DirectMode, ["Global"] = mode == MacRuleEngine.GlobalMode,
            ["RemoteRuleSets"] = ConvertRuleSets(mac["rules"]?["remote"], true)
        };
        CopyPortable(mac, windows, true);
        if (mac["speed"]?["latencyColors"] is JsonArray colors && colors.Count == 4)
            for (int i = 0; i < 4; i++) (i == 0 ? windows : ui)[DelayFields[i]] = (int)colors[i]!.GetValue<double>();
        return windows;
    }

    internal static JsonObject ImportPortable(JsonObject windows)
    {
        if (windows["Sources"] is not JsonArray sources) return windows;
        if (sources.Count > 3000) throw new VaultProblem("来源数量超出限制");
        var origins = new JsonArray();
        var nodes = new JsonArray();
        var favorites = new JsonArray();
        var selected = Strings(windows["Favorites"]).ToHashSet();
        var ids = new Dictionary<string, string>();
        foreach (var item in sources)
        {
            var source = item?.AsObject() ?? throw new VaultProblem("来源无效");
            var name = source["Name"]?.GetValue<string>() ?? throw new VaultProblem("缺少来源名称");
            var key = Guid.NewGuid().ToString("N");
            origins.Add((JsonNode)new JsonObject
            {
                ["key"] = key, ["name"] = name, ["url"] = source["Url"]?.ToString() ?? "",
                ["remark"] = source["Remark"]?.ToString() ?? "", ["hours"] = source["Hours"]?.DeepClone() ?? 24,
                ["options"] = source["Request"]?.DeepClone() ?? JsonNode.Parse("""{"Mode":"auto","Headers":{},"UserAgent":"","CrossOrigin":false}"""),
                ["agent"] = source["DetectedAgent"]?.ToString() ?? "", ["usage"] = source["Usage"]?.ToString() ?? "",
                ["percent"] = source["RemainingPercent"]?.DeepClone(), ["updated"] = source["Updated"]?.DeepClone(),
                ["expires"] = source["Expires"]?.GetValue<DateTimeOffset>().ToUnixTimeSeconds()
            });
            var parsed = SubscriptionImport.Parse(source["Body"]?.GetValue<string>() ?? "");
            if (parsed.Errors.Count != 0 || parsed.Lines.Count == 0 || parsed.Lines.Count + nodes.Count > 3000)
                throw new VaultProblem("备份来源无法完整解析，请检查节点格式和数量");
            foreach (var config in parsed.Lines)
            {
                var id = "M" + (nodes.Count + 1);
                var title = config["name"].ToString()!;
                var type = config["type"].ToString()!;
                var nodeKey = $"节点/{name}/{title}";
                if (selected.Contains(nodeKey)) favorites.Add((JsonNode)id);
                if (type == "hysteria2") config.TryAdd("handshake-timeout", 10);
                ids.TryAdd(NodeSignature(type, config), id);
                config["name"] = id;
                nodes.Add((JsonNode)new JsonObject
                {
                    ["id"] = id, ["name"] = title, ["type"] = type, ["source"] = key, ["config"] = JsonNodes.FromMap(config),
                    ["alias"] = windows["NodeRemarks"]?[nodeKey]?.ToString() ?? ""
                });
            }
        }
        string? Id(JsonNode? sig) => ids.GetValueOrDefault(sig?.ToString() ?? "");
        var selections = windows["Selections"];
        var pinned = Id(windows["ManualPrimary"]);
        var failed = Strings(windows["FailedPrimaries"]?["MAIN"]).Where(ids.ContainsKey).Select(sig => ids[sig]);
        var mode = windows["DirectMode"]?.GetValue<bool>() == true ? MacRuleEngine.DirectMode :
            windows["Global"]?.GetValue<bool>() == true ? MacRuleEngine.GlobalMode : MacRuleEngine.RuleMode;
        var colors = new JsonArray();
        int[] defaults = [80, 150, 250, 400];
        for (int i = 0; i < 4; i++)
            colors.Add((JsonNode)(double)((i == 0 ? windows : windows["Ui"])?[DelayFields[i]]?.GetValue<int>() ?? defaults[i]));
        var mac = new JsonObject
        {
            ["version"] = 1, ["sources"] = origins, ["lines"] = nodes, ["favorites"] = favorites, ["pinned"] = pinned,
            ["active"] = pinned ?? Id(selections?["MAIN"]) ?? Id(windows["Last"]),
            ["routing"] = new JsonObject { ["strategy"] = NewStrategy(), ["preferred"] = Id(windows["Backup"]),
                ["secondary"] = Id(windows["Backup2"]), ["failedPrimaries"] = JsonNodes.FromStrings(failed),
                ["googleLine"] = Id(selections?["GOOGLE"]), ["aiLine"] = Id(selections?["AI"]) },
            ["rules"] = new JsonObject { ["mode"] = mode, ["user"] = new JsonArray(),
                ["remote"] = ConvertRuleSets(windows["RemoteRuleSets"], false) },
            ["speed"] = new JsonObject { ["budget"] = 8, ["daily"] = 100, ["source"] = "自动", ["custom"] = "",
                ["history"] = new JsonArray(), ["latencyColors"] = colors, ["downloadColors"] = new JsonArray(0.3, 1, 2, 5, 10) }
        };
        CopyPortable(mac, windows, false);
        return mac;
    }
}
