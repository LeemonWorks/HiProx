using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private sealed record RuleSet(string Id, string Name, string Url, string Action, bool Enabled, DateTime Updated, MacUserRule[] Rules);
    private const int MaxRemoteRules = 2000;
    private List<MacUserRule> userRules = [];
    private List<RuleSet> ruleSets = [];
    private string routingMode = MacRuleEngine.RuleMode;

    private IEnumerable<MacUserRule> EnabledRemoteRules() => ruleSets.Where(set => set.Enabled).SelectMany(set => set.Rules);

    private JsonObject CoreSettings(Line[]? nodes = null, HashSet<string>? rejected = null, bool? tun = null)
    {
        nodes ??= lines;
        rejected ??= excluded;
        string? Route(string key)
        {
            if (routingMode != MacRuleEngine.RuleMode || ServiceRegion(key).Length == 0) return null;
            return ServiceLine(key, nodes, rejected) == null ? "REJECT" : key;
        }
        var useTun = tun ?? core?.TunActive == true;
        var dns = new JsonObject { ["enable"] = true, ["cache-algorithm"] = "arc", ["ipv6"] = StrategyBool("IPv6"),
            ["enhanced-mode"] = useTun ? "fake-ip" : "redir-host", ["fake-ip-range"] = "198.18.0.1/16" };
        var upstream = StrategyDns("Dns");
        var node = StrategyDns("NodeDns");
        dns["nameserver"] = JsonNodes.FromStrings(upstream.Length > 0 ? upstream : useTun
            ? ["https://1.1.1.1/dns-query", "https://1.0.0.1/dns-query"] : ["system"]);
        if (node.Length > 0 || useTun || upstream.Length > 0)
            dns["proxy-server-nameserver"] = JsonNodes.FromStrings(node.Length > 0 ? node :
                upstream.Length > 0 ? upstream : ["1.1.1.1", "1.0.0.1"]);
        ConfigureSmartDns(dns);
        var result = new JsonObject
        {
            ["mixed-port"] = StrategyNumber("Port"),
            ["GOOGLE"] = ServiceLine("GOOGLE", nodes, rejected),
            ["AI"] = ServiceLine("AI", nodes, rejected),
            ["rules"] = JsonNodes.FromStrings(MacRuleEngine.Compile(userRules, EnabledRemoteRules(), routingMode,
                Route("GOOGLE"), Route("AI"),
                File.Exists(CoreProcess.GeoPath(executable)))),
            ["dns"] = dns, ["ipv6"] = StrategyBool("IPv6"), ["tcp-concurrent"] = StrategyBool("TcpConcurrent")
        };
        if (StrategyNumber("KeepAliveSeconds") > 0) result["keep-alive-interval"] = StrategyNumber("KeepAliveSeconds");
        var idle = StrategyNumber("KeepAliveIdle");
        if (idle == 0) idle = StrategyNumber("KeepAliveSeconds");
        if (idle > 0) result["keep-alive-idle"] = idle;
        return result;
    }

    private string[] StrategyDns(string key) => strategy[key]!.GetValue<string>()
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(server => IPAddress.TryParse(server, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{ip}]" : server).ToArray();

    private void RulePreview(JsonElement message)
    {
        var reply = new JsonObject { ["kind"] = "rulePreview", ["id"] = Int(message, "id") };
        try
        {
            var changes = MacRuleEngine.Read(message);
            var host = String(message, "host") ?? "";
            var process = String(message, "process") ?? "";
            var labels = ruleSets.Where(set => set.Enabled).SelectMany(set => set.Rules
                .Select((rule, i) => $"远程规则集「{set.Name}」第 {i + 1} 条")).ToArray();
            var update = MacRuleEngine.Preview(changes, EnabledRemoteRules(), host, process, routingMode, traffic.Google != "", traffic.AI != "", labels);
            var current = MacRuleEngine.Preview(userRules, EnabledRemoteRules(), host, process, routingMode, traffic.Google != "", traffic.AI != "", labels);
            reply["rows"] = MacRuleEngine.Write(changes);
            reply["result"] = update.Result;
            reply["conflict"] = update.Conflict;
            reply["warnings"] = JsonNodes.FromStrings(update.Warnings);
            reply["current"] = current.Result;
            reply["currentConflict"] = current.Conflict;
        }
        catch (InvalidDataException error) { reply["error"] = error.Message; }
        Send(reply);
    }

    private async Task RuleCommandAsync(string action, JsonElement message, bool allowPrompt = true)
    {
        if (action == "rulePreview") { RulePreview(message); return; }
        if (speedStop is not null || siteStop is not null) { Publish("请先结束当前测速或网站检测。"); return; }
        var previousRules = userRules;
        var previousSets = ruleSets;
        var previousMode = routingMode;
        var oldRules = CoreSettings()["rules"];
        importing = true;
        Publish();
        var applied = false;
        string? notice = null;
        try
        {
            if (action == "saveRules") userRules = MacRuleEngine.Read(message);
            else if (action == "remoteRules") ruleSets = await ChangeRuleSetAsync(message).ConfigureAwait(false);
            else routingMode = Bool(message, "direct") ? MacRuleEngine.DirectMode :
                Bool(message, "enable") ? MacRuleEngine.GlobalMode : MacRuleEngine.RuleMode;
            var settings = CoreSettings();
            if (core is not null && !JsonNode.DeepEquals(oldRules, settings["rules"]))
            {
                if (Connected && !await RoutesReadyAsync(core, lifetime.Token).ConfigureAwait(false))
                    throw new InvalidDataException("主线或服务线路未通过验证，未切换配置。");
                await core.ReconfigureAsync(settings, routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
                applied = true;
            }
            VaultSnapshotBeforeChange("rules", allowPrompt);
            SaveProfile(sources, lines, active, pinned);
            if (applied) ResetSites();
            if (action == "remoteRules")
            {
                if (String(message, "id") is { } id) retryRule.Remove(id);
                nextRuleCheck = default;
            }
            if (action == "saveRules") Send(new JsonObject { ["kind"] = "rulesSaved", ["rows"] = MacRuleEngine.Write(userRules) });
            notice = "分流设置已应用。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException)
        {
            userRules = previousRules;
            ruleSets = previousSets;
            routingMode = previousMode;
            notice = error is InvalidDataException ? error.Message : "分流设置未能应用。";
            if (applied && core is not null)
            {
                try { await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false); }
                catch (HttpRequestException) { notice = "内核未确认恢复原规则，请重新打开 HiProx。"; }
            }
        }
        finally { importing = false; Publish(notice); }
    }

    private async Task<List<RuleSet>> ChangeRuleSetAsync(JsonElement message)
    {
        var list = ruleSets.ToList();
        var command = String(message, "command");
        var index = list.FindIndex(set => set.Id == String(message, "id"));
        switch (command)
        {
            case "add":
                var name = (String(message, "name") ?? "").Trim();
                var url = (String(message, "url") ?? "").Trim();
                var action = String(message, "action") ?? "";
                if (name.Length is < 1 or > 80 || name.Any(char.IsControl) || !ValidEndpoint(url, true) ||
                    action is not ("MAIN" or "DIRECT" or "REJECT") || list.Count >= 16 || list.Any(set => new Uri(set.Url).AbsoluteUri == new Uri(url).AbsoluteUri))
                    throw new InvalidDataException("请填写有效、唯一的 HTTPS 规则集与名称");
                list.Add(await FetchRuleSetAsync(new RuleSet(Guid.NewGuid().ToString("N"), name, url, action, true, default, [])).ConfigureAwait(false));
                break;
            case "update" when index >= 0:
                list[index] = await FetchRuleSetAsync(list[index]).ConfigureAwait(false);
                break;
            case "enable" when index >= 0:
                list[index] = list[index] with { Enabled = Bool(message, "enabled") };
                break;
            case "remove" when index >= 0:
                list.RemoveAt(index);
                break;
            default: throw new InvalidDataException("规则集已变化，请重新选择");
        }
        return list;
    }

    private async Task<RuleSet> FetchRuleSetAsync(RuleSet source)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = core is not null, Proxy = core is { } current ? new WebProxy($"http://127.0.0.1:{current.ProxyPort}") : null,
            UseCookies = false, AllowAutoRedirect = false
        });
        try
        {
            using var response = await http.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException($"规则集返回 HTTP {(int)response.StatusCode}");
            const int limit = 512 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("规则集超过 512 KiB");
            await using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var body = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await input.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) != 0)
            {
                if (body.Length + count > limit) throw new InvalidDataException("规则集超过 512 KiB");
                body.Write(buffer, 0, count);
            }
            var text = new UTF8Encoding(false, true).GetString(body.ToArray()).TrimStart('\uFEFF');
            return source with { Rules = ParseRemoteRules(text, source.Action), Updated = DateTime.UtcNow };
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        { throw new InvalidDataException("规则集下载超时，沿用缓存。"); }
        catch (DecoderFallbackException) { throw new InvalidDataException("规则集必须使用 UTF-8"); }
        catch (HttpRequestException) { throw new InvalidDataException("规则集下载失败，沿用缓存。"); }
    }

    internal static MacUserRule[] ParseRemoteRules(string text, string action)
    {
        var rows = new JsonArray();
        void Add(string line)
        {
            if (rows.Count >= MaxRemoteRules) throw new InvalidDataException("规则集最多 2000 条");
            var items = line.Split(',', StringSplitOptions.TrimEntries);
            if (items.Length != 2 && !(items.Length == 3 && items[0] is ("IP-CIDR" or "IP-CIDR6") && items[2] == "no-resolve"))
                throw new InvalidDataException($"远程规则第 {rows.Count + 1} 条 · 请使用 类型,目标 格式");
            rows.Add((JsonNode)new JsonObject { ["Type"] = items[0], ["Value"] = items[1], ["Action"] = action, ["Enabled"] = true });
        }
        var visible = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0 && !line.StartsWith('#')).ToArray();
        if (visible.Length == 0) throw new InvalidDataException("规则集没有规则");
        if (visible[0].StartsWith("payload", StringComparison.Ordinal))
        {
            try
            {
                var parser = new Parser(new StringReader(text));
                parser.Consume<StreamStart>(); parser.Consume<DocumentStart>(); parser.Consume<MappingStart>();
                if (parser.Consume<Scalar>().Value != "payload") throw new InvalidDataException("YAML 需要 payload 列表");
                parser.Consume<SequenceStart>();
                while (parser.TryConsume<Scalar>(out var line)) Add(line.Value);
                parser.Consume<SequenceEnd>(); parser.Consume<MappingEnd>(); parser.Consume<DocumentEnd>(); parser.Consume<StreamEnd>();
            }
            catch (YamlException) { throw new InvalidDataException("规则集需为纯文本或 Clash classical YAML"); }
        }
        else foreach (var line in visible) Add(line);
        if (rows.Count == 0) throw new InvalidDataException("规则集没有规则");
        using var json = JsonDocument.Parse(rows.ToJsonString());
        return MacRuleEngine.Read(json.RootElement).ToArray();
    }

    private JsonArray RemoteRuleRows()
    {
        var rows = new JsonArray();
        foreach (var set in ruleSets)
            rows.Add((JsonNode)new JsonObject { ["id"] = set.Id, ["name"] = set.Name, ["action"] = set.Action,
                ["enabled"] = set.Enabled, ["count"] = set.Rules.Length, ["updated"] = JsonValue.Create(set.Updated) });
        return rows;
    }

    private JsonObject SaveRules()
    {
        var remote = new JsonArray();
        foreach (var set in ruleSets)
            remote.Add((JsonNode)new JsonObject { ["id"] = set.Id, ["name"] = set.Name, ["url"] = set.Url, ["action"] = set.Action,
                ["enabled"] = set.Enabled, ["updated"] = JsonValue.Create(set.Updated), ["rules"] = MacRuleEngine.Write(set.Rules) });
        return new JsonObject { ["mode"] = routingMode, ["user"] = MacRuleEngine.Write(userRules), ["remote"] = remote };
    }

    private void RestoreRules(JsonObject profile)
    {
        if (profile["rules"] is not JsonObject saved) return;
        routingMode = saved["mode"]!.GetValue<string>();
        using var json = JsonDocument.Parse(saved["user"]!.ToJsonString());
        userRules = MacRuleEngine.Read(json.RootElement);
        foreach (var item in saved["remote"]!.AsArray())
        {
            var value = item!.AsObject();
            var url = value["url"]!.GetValue<string>();
            if (!ValidEndpoint(url, true)) throw new InvalidDataException("规则集下载地址无效");
            using var rows = JsonDocument.Parse(value["rules"]!.ToJsonString());
            ruleSets.Add(new RuleSet(value["id"]!.GetValue<string>(), value["name"]!.GetValue<string>(), url,
                value["action"]!.GetValue<string>(), value["enabled"]!.GetValue<bool>(),
                value["updated"]!.GetValue<DateTime>(), MacRuleEngine.Read(rows.RootElement).ToArray()));
        }
    }
}
