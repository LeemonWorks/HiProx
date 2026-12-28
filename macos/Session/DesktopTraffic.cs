using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private sealed record TrafficOptions(string Region, string Google, string AI, bool Strict, string[] Exclude, string Keywords);
    private TrafficOptions traffic = new("", "", "", false, [], "");
    private HashSet<string> excluded = [];
    private int duplicateRevision;
    private bool checkingDuplicates;
    private Dictionary<string, string> duplicateReasons = new();
    private readonly Dictionary<string, string> entrySamples = new(), exitAddresses = new();

    private Task? duplicateTask;
    private DateTime nextDuplicateCheck;
    private void StartDuplicateChecks(CancellationToken token)
    {
        var checkEntry = traffic.Exclude.Contains("入口重复");
        var checkExit = traffic.Exclude.Contains("出口重复");
        if (checkingDuplicates || core == null || !checkEntry && !checkExit || active == null ||
            duplicateRevision == generation && DateTime.UtcNow < nextDuplicateCheck) return;
        duplicateRevision = generation;
        checkingDuplicates = true;
        var primary = ServiceKeys().Select(k => ServiceLine(k, lines, excluded)).Append(active).ToHashSet();
        var filters = ExcludedNodes(lines, sources);
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Line>(lines.Where(l => !filters.Contains(l.Id))
            .OrderByDescending(l => primary.Contains(l.Id)).ThenBy(l => l.IsNotice));
        duplicateTask = CheckDuplicatesAsync(core, generation, queue, checkEntry, checkExit, token);
    }

    private async Task CheckDuplicatesAsync(CoreProcess current, int revision,
        System.Collections.Concurrent.ConcurrentQueue<Line> queue, bool checkEntry, bool checkExit, CancellationToken token)
    {
        var results = new System.Collections.Concurrent.ConcurrentDictionary<string, (string Entry, string Exit)>();
        async Task Worker(int lane)
        {
            while (!token.IsCancellationRequested && current == core && revision == duplicateRevision && queue.TryDequeue(out var line))
            {
                string entry = "", exit = "";
                if (checkEntry)
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stop.CancelAfter(3000);
                    try
                    {
                        var ips = await Dns.GetHostAddressesAsync((string)line.Config["server"], stop.Token).ConfigureAwait(false);
                        if (ips.Length == 1) entry = $"{ips[0]}|{line.Config.GetValueOrDefault("port")}";
                    }
                    catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException)
                    { token.ThrowIfCancellationRequested(); }
                }
                if (checkExit)
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stop.CancelAfter(6500);
                    try
                    {
                        using var http = await current.OpenCheckAsync(lane, line.Id, stop.Token).ConfigureAwait(false);
                        exit = await PublicExitAsync(http, false, stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
                    { token.ThrowIfCancellationRequested(); }
                }
                results[line.Id] = (entry, exit);
            }
        }
        try
        {
            await Task.WhenAll(Enumerable.Range(0, checkExit ? 3 : 6).Select(Worker)).ConfigureAwait(false);
            await commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (revision != generation || revision != duplicateRevision || core != current) return;
                var kept = ServiceKeys().Select(k => ServiceLine(k, lines, excluded)).Append(active).ToHashSet();
                var entries = new HashSet<string>();
                var exits = new HashSet<string>();
                var next = ExcludedNodes(lines, sources);
                var reasons = new Dictionary<string, string>();
                int unknown = 0;
                entrySamples.Clear();
                exitAddresses.Clear();
                foreach (var line in lines.OrderByDescending(l => kept.Contains(l.Id))
                    .ThenBy(l => routeQuality.GetValueOrDefault(l.Id)?.Failures > 0).ThenBy(l => l.IsNotice))
                {
                    if (next.Contains(line.Id) || !results.TryGetValue(line.Id, out var pair)) continue;
                    entrySamples[line.Id] = pair.Entry;
                    exitAddresses[line.Id] = pair.Exit;
                    if (checkEntry && pair.Entry == "" || checkExit && pair.Exit == "") unknown++;
                    if (pair.Exit != "" && JournalOf(line.Id).Observe(new ExitObservation(DateTime.UtcNow, pair.Exit, "", "", "")))
                        exitDirty = true;
                    if (!kept.Contains(line.Id) && entrySamples[line.Id] != "" && entries.Contains(pair.Entry)) reasons[line.Id] = "入口重复";
                    else if (!kept.Contains(line.Id) && pair.Exit != "" && exits.Contains(pair.Exit)) reasons[line.Id] = "出口重复";
                    if (reasons.ContainsKey(line.Id)) next.Add(line.Id);
                    else { entries.Add(pair.Entry); exits.Add(pair.Exit); }
                }
                if (!next.SetEquals(excluded))
                    await current.ReconfigureAsync(CoreSettings(lines, next), routePaused ? "REJECT" : active, token).ConfigureAwait(false);
                excluded = next;
                duplicateReasons = reasons;
                nextDuplicateCheck = unknown == 0 ? DateTime.MaxValue : DateTime.UtcNow.AddMinutes(5);
                checkingDuplicates = false;
                Publish($"重复检查完成，排除 {reasons.Count} 条，未确认 {unknown} 条。");
            }
            finally { commands.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            nextDuplicateCheck = DateTime.UtcNow.AddMinutes(5);
            Publish("重复检查未完成，稍后重试。");
        }
        finally { checkingDuplicates = false; }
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
        var available = nodes.Where(line => !line.IsNotice && !rejected.Contains(line.Id));
        var best = available.Where(line => region.Length == 0 || line.Region == region)
            .OrderByDescending(line => line.Id == current).ThenByDescending(line => routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0)
            .FirstOrDefault();
        if (best is not null) return best.Id;
        if (traffic.Strict && nodes.Length != 0) return null;
        return available.FirstOrDefault(line => line.Id == current)?.Id ?? available.FirstOrDefault()?.Id;
    }

    private readonly Dictionary<string, Policy> servicePolicies = new() { ["AI"] = new(), ["GOOGLE"] = new() };
    private readonly Dictionary<string, string> serviceSelections = new();

    private string ServiceRegion(string key) => key == "GOOGLE" ? traffic.Google : traffic.AI;

    private string? ServiceLine(string key, Line[] nodes, HashSet<string> rejected)
    {
        var region = ServiceRegion(key);
        if (region.Length == 0 || routingMode != MacRuleEngine.RuleMode) return null;
        var selected = serviceSelections.GetValueOrDefault(key);
        var eligible = nodes.Where(line => !rejected.Contains(line.Id) && !line.IsNotice &&
            (!traffic.Strict || line.Region == region));
        return eligible.FirstOrDefault(line => line.Id == selected)?.Id ??
            eligible.FirstOrDefault(line => line.Region == region)?.Id ?? eligible.FirstOrDefault()?.Id;
    }

    private IEnumerable<string> ServiceKeys() => new[] { "GOOGLE", "AI" }.Where(key => ServiceRegion(key).Length > 0 && routingMode == MacRuleEngine.RuleMode);

    private async Task MaintainServicesAsync(CoreProcess current, DateTime now, CancellationToken token)
    {
        if (StrategyMode == "manual") return;
        var failed = new HashSet<string>();
        ranking.Strategy = (StrategyMode, StrategyNumber("OrdinarySeconds"));
        foreach (var key in ServiceKeys())
        {
            var region = ServiceRegion(key);
            var id = ServiceLine(key, lines, excluded);
            if (id is null) continue;
            if (routeQuality.GetValueOrDefault(id) is not { } quality) continue;
            var failing = failed.Contains(id) || quality.Failed(now, StrategyNumber("FailoverFailures"));
            if (failing && !failed.Contains(id))
            {
                if ((await ProbeRouteAsync(current, id, token).ConfigureAwait(false)).LastMs > 0) continue;
                failed.Add(id);
            }
            var signature = SignatureOf(id);
            var candidates = lines.Where(line => !line.IsNotice && !excluded.Contains(line.Id) && line.Identity != signature &&
                (!traffic.Strict || line.Region == region) && Recovered(line.Id, now) &&
                (failing || routeQuality.GetValueOrDefault(line.Id)?.Ready(now) == true))
                .OrderByDescending(line => line.Region == region)
                .ThenByDescending(line => serviceStandbys[key].Contains(line.Identity))
                .ThenBy(line => serviceFailed[key].Contains(line.Identity))
                .ThenByDescending(line => exitJournal.GetValueOrDefault(line.Identity)?.Score ?? routeQuality.GetValueOrDefault(line.Id)?.Score ?? 0)
                .DistinctBy(line => line.Identity).Take(2).ToArray();
            if (candidates.Length > 0)
            {
                serviceStandbys[key].Clear();
                serviceStandbys[key].UnionWith(candidates.Select(l => l.Identity));
            }
            var policy = servicePolicies[key];
            if (!failing)
            {
                if (!quality.Ready(now) || StrategyMode is not ("performance" or "speed" or "latency") ||
                    !policy.CanOptimize(now)) continue;
                var winner = candidates.FirstOrDefault(l => !serviceFailed[key].Contains(l.Identity) &&
                    ranking.Gain(RankLine(id, now), RankLine(l.Id, now), now).HasValue);
                if (winner == null) { policy.ResetImprovement(); continue; }
                if (!policy.Improved(quality, routeQuality[winner.Id], now)) continue;
                candidates = [winner];
            }
            foreach (var candidate in candidates)
            {
                if ((await ProbeRouteAsync(current, candidate.Id, token).ConfigureAwait(false)).LastMs <= 0) continue;
                var previous = serviceSelections.GetValueOrDefault(key);
                serviceSelections[key] = candidate.Id;
                var switched = false;
                try
                {
                    await current.SelectServiceAsync(key, candidate.Id, token).ConfigureAwait(false);
                    switched = true;
                    SaveProfile(sources, lines, active, pinned);
                }
                catch
                {
                    if (previous is null) serviceSelections.Remove(key);
                    else serviceSelections[key] = previous;
                    if (switched) await current.SelectServiceAsync(key, id, token).ConfigureAwait(false);
                    throw;
                }
                policy.Selected(now, StrategyNumber("ProtectionMinutes"));
                if (failing)
                {
                    serviceFailed[key].Add(signature);
                    Quarantine(id, now);
                }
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
        var previousServices = new Dictionary<string, string>(serviceSelections);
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
            if (before.Google != traffic.Google) serviceSelections.Remove("GOOGLE");
            if (before.AI != traffic.AI) serviceSelections.Remove("AI");
            excluded = ExcludedNodes(lines, sources);
            var choice = RegionalLine(lines, excluded, traffic.Region, active);
            if (lines.Length != 0 && traffic.Strict && new[] { traffic.Google, traffic.AI }
                .Any(area => area.Length > 0 && !lines.Any(line => !excluded.Contains(line.Id) && line.Region == area)))
                throw new InvalidDataException("指定服务地区没有可用线路。");
            if (choice is null && lines.Length != 0) throw new InvalidDataException("没有可用候选，请减少过滤条件。");
            VaultSnapshotBeforeChange("routing");
            if (core is not null && choice is not null)
            {
                foreach (var key in ServiceKeys())
                {
                    var selected = ServiceLine(key, lines, excluded);
                    if (selected == null || (await ProbeRouteAsync(core, selected, lifetime.Token).ConfigureAwait(false)).LastMs <= 0)
                        throw new InvalidDataException(key + " 服务线路验证失败。");
                }
                if (choice != active && (await ProbeRouteAsync(core, choice, lifetime.Token).ConfigureAwait(false)).LastMs <= 0)
                    throw new InvalidDataException("候选线路验证失败。");
                await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : choice, lifetime.Token, oldActive).ConfigureAwait(false);
                applied = true;
            }
            if (active != choice) pinned = null;
            active = choice;
            SaveProfile(sources, lines, active, pinned);
            duplicateRevision = 0;
            duplicateReasons.Clear();
            ResetSites();
            Publish("选路与排除设置已应用。");
        }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException)
        {
            traffic = before;
            serviceSelections.Clear();
            foreach (var pair in previousServices) serviceSelections[pair.Key] = pair.Value;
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
