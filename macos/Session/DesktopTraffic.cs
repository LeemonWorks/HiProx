using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private sealed record TrafficOptions(string Region, string Google, string AI, bool Strict, string[] Exclude, string Keywords);
    private TrafficOptions traffic = new("", "", "", false, [], "");
    private HashSet<string> excluded = [];
    private int duplicateRevision;
    private readonly Dictionary<string, string> entrySamples = new(), exitAddresses = new();

    private async Task CheckDuplicateAsync(CancellationToken token)
    {
        var checkEntry = traffic.Exclude.Contains("入口重复");
        var checkExit = traffic.Exclude.Contains("出口重复");
        if ((!checkEntry && !checkExit) || core is null || active is null) return;
        if (duplicateRevision != generation)
        {
            entrySamples.Clear();
            exitAddresses.Clear();
            duplicateRevision = generation;
        }
        var line = lines.OrderByDescending(l => l.Id == active).FirstOrDefault(l => !excluded.Contains(l.Id) &&
            ((checkEntry && !entrySamples.ContainsKey(l.Id)) || (checkExit && !exitAddresses.ContainsKey(l.Id))));
        if (line is null) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        if (checkEntry)
        {
            entrySamples[line.Id] = "";
            try
            {
                var ips = await Dns.GetHostAddressesAsync((string)line.Config["server"], deadline.Token).ConfigureAwait(false);
                if (ips.Length == 1) entrySamples[line.Id] = $"{ips[0]}|{line.Config.GetValueOrDefault("port")}";
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or ArgumentException or OperationCanceledException)
            { token.ThrowIfCancellationRequested(); }
        }
        if (checkExit)
        {
            exitAddresses[line.Id] = "";
            using var http = await core.OpenBenchmarkAsync(line.Id, deadline.Token).ConfigureAwait(false);
            http.MaxResponseContentBufferSize = 256;
            exitAddresses[line.Id] = await PublicExitAsync(http, false, deadline.Token).ConfigureAwait(false);
        }
        var entries = new HashSet<string>();
        var exits = new HashSet<string>();
        var next = ExcludedNodes(lines, sources);
        foreach (var candidate in lines.OrderByDescending(l => l.Id == active))
        {
            if (next.Contains(candidate.Id)) continue;
            var entry = entrySamples.GetValueOrDefault(candidate.Id);
            var exit = exitAddresses.GetValueOrDefault(candidate.Id);
            if ((checkEntry && !string.IsNullOrEmpty(entry) && entries.Contains(entry)) ||
                (checkExit && !string.IsNullOrEmpty(exit) && exits.Contains(exit)))
                next.Add(candidate.Id);
            else
            {
                if (!string.IsNullOrEmpty(entry)) entries.Add(entry);
                if (!string.IsNullOrEmpty(exit)) exits.Add(exit);
            }
        }
        if (next.SetEquals(excluded)) return;
        var previous = excluded;
        excluded = next;
        try { await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, token).ConfigureAwait(false); }
        catch { excluded = previous; throw; }
        Publish();
    }

    private HashSet<string> ExcludedNodes(Line[] nodes, Source[] origins)
    {
        if (traffic.Exclude.Length == 0 && traffic.Keywords.Length == 0) return [];
        var filters = traffic.Exclude.ToHashSet();
        var words = traffic.Keywords.Split([',', '，', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var seen = new HashSet<string>();
        var blocked = nodes.Where(line => filters.Contains("地区/" + line.Region)).Select(line => line.Identity).ToHashSet();
        var names = origins.ToDictionary(source => source.Key, source => source.Name);
        var rejected = new HashSet<string>();
        foreach (var line in nodes)
        {
            if (blocked.Contains(line.Identity) || filters.Contains("协议/" + line.Type) ||
                filters.Contains($"节点/{names[line.SourceKey]}/{line.Name}") ||
                words.Any(word => line.Name.Contains(word, StringComparison.OrdinalIgnoreCase)) ||
                filters.Contains("提示信息") && line.IsNotice ||
                filters.Contains("重复节点") && !seen.Add(line.Identity))
                rejected.Add(line.Id);
        }
        return rejected;
    }

    private string? RegionalLine(Line[] nodes, HashSet<string> rejected, string region, string? current)
    {
        var available = nodes.Where(line => !rejected.Contains(line.Id));
        var best = available.Where(line => region.Length == 0 || line.Region == region)
            .OrderByDescending(line => line.Id == current).ThenByDescending(line => routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0)
            .FirstOrDefault();
        if (best is not null) return best.Id;
        if (traffic.Strict && nodes.Length != 0) return null;
        return available.FirstOrDefault(line => line.Id == current)?.Id ?? available.FirstOrDefault()?.Id;
    }

    private readonly Dictionary<string, string> serviceSelections = new();

    private string? ServiceLine(string region, Line[] nodes, HashSet<string> rejected)
    {
        if (region.Length == 0 || routingMode != MacRuleEngine.RuleMode) return null;
        var selected = serviceSelections.GetValueOrDefault(region);
        var eligible = nodes.Where(line => !rejected.Contains(line.Id) && !line.IsNotice &&
            (!traffic.Strict || line.Region == region));
        return eligible.FirstOrDefault(line => line.Id == selected)?.Id ??
            eligible.FirstOrDefault(line => line.Region == region)?.Id ?? eligible.FirstOrDefault()?.Id;
    }

    private IEnumerable<string> ServiceRegions() => new[] { traffic.Google, traffic.AI }
        .Where(region => region.Length > 0 && routingMode == MacRuleEngine.RuleMode).Distinct();

    private async Task MaintainServicesAsync(CoreProcess current, DateTime now, CancellationToken token)
    {
        if (StrategyMode == "manual") return;
        foreach (var region in ServiceRegions())
        {
            var id = ServiceLine(region, lines, excluded);
            if (id is null || routeQuality.GetValueOrDefault(id) is not { } quality ||
                !quality.Failed(now, StrategyNumber("FailoverFailures"))) continue;
            if ((await ProbeRouteAsync(current, id, token).ConfigureAwait(false)).LastMs > 0) continue;
            var signature = SignatureOf(id);
            var candidates = lines.Where(line => !line.IsNotice && !excluded.Contains(line.Id) && line.Identity != signature &&
                (!traffic.Strict || line.Region == region) && Recovered(line.Id, now))
                .OrderByDescending(line => line.Region == region)
                .ThenByDescending(line => routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0)
                .DistinctBy(line => line.Identity).Take(2);
            foreach (var candidate in candidates)
            {
                if ((await ProbeRouteAsync(current, candidate.Id, token).ConfigureAwait(false)).LastMs <= 0) continue;
                var previous = serviceSelections.GetValueOrDefault(region);
                serviceSelections[region] = candidate.Id;
                try
                {
                    await current.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, token).ConfigureAwait(false);
                }
                catch
                {
                    if (previous is null) serviceSelections.Remove(region);
                    else serviceSelections[region] = previous;
                    throw;
                }
                Quarantine(id, now);
                ResetSites();
                SaveAndPublish("服务线路已验证并切换。");
                break;
            }
        }
    }

    private async Task TrafficCommandAsync(string op, JsonElement message)
    {
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或站点检测。"); return; }
        var before = traffic;
        var oldActive = active;
        var oldExcluded = excluded;
        var oldPinned = pinned;
        var applied = false;
        try
        {
            traffic = op == "filters"
                ? traffic with { Exclude = ReadStrings(message, "exclude", 4096), Keywords = String(message, "keywords")?.Trim() ?? "" }
                : traffic with { Region = String(message, "region") ?? "", Google = String(message, "google") ?? "",
                    AI = String(message, "ai") ?? "", Strict = Bool(message, "strict") };
            excluded = ExcludedNodes(lines, sources);
            var choice = RegionalLine(lines, excluded, traffic.Region, active);
            if (lines.Length != 0 && traffic.Strict && new[] { traffic.Google, traffic.AI }
                .Any(area => area.Length > 0 && !lines.Any(line => !excluded.Contains(line.Id) && line.Region == area)))
                throw new InvalidDataException("指定服务地区没有可用线路。");
            if (choice is null && lines.Length != 0) throw new InvalidDataException("没有可用候选，请减少过滤条件。");
            VaultSnapshotBeforeChange("routing");
            if (core is not null && choice is not null)
            {
                if (choice != active && (await ProbeRouteAsync(core, choice, lifetime.Token).ConfigureAwait(false)).LastMs <= 0)
                    throw new InvalidDataException("候选线路验证失败。");
                await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : choice, lifetime.Token, oldActive).ConfigureAwait(false);
                applied = true;
            }
            if (active != choice) pinned = null;
            active = choice;
            SaveProfile(sources, lines, active, pinned);
            duplicateRevision = 0;
            ResetSites();
            Publish("选路与排除设置已应用。");
        }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException)
        {
            traffic = before;
            active = oldActive;
            excluded = oldExcluded;
            pinned = oldPinned;
            if (applied && core is not null)
                await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
            Publish(error is InvalidDataException ? error.Message : "选路设置未能应用。");
        }
    }

    private JsonObject SaveTraffic() => new()
    {
        ["region"] = traffic.Region, ["google"] = traffic.Google, ["ai"] = traffic.AI, ["strict"] = traffic.Strict,
        ["exclude"] = JsonNodes.FromStrings(traffic.Exclude), ["keywords"] = traffic.Keywords
    };

    private void RestoreTraffic(JsonObject profile, Line[] nodes, Source[] origins)
    {
        var saved = profile["traffic"] as JsonObject;
        traffic = new(saved?["region"]?.GetValue<string>() ?? "", saved?["google"]?.GetValue<string>() ?? "",
            saved?["ai"]?.GetValue<string>() ?? "", saved?["strict"]?.GetValue<bool>() ?? false,
            Strings(saved?["exclude"]), saved?["keywords"]?.GetValue<string>() ?? "");
        excluded = ExcludedNodes(nodes, origins);
    }
}
