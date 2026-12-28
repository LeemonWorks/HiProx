using System.Text.Json;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private string? failoverFrom;
    private int failoverRounds;
    private DateTime failoverAt;
    private bool selectorUncertain;
    private readonly HashSet<string> standbySignatures = [];
    private readonly Dictionary<string, HashSet<string>> serviceFailed = new() { ["GOOGLE"] = [], ["AI"] = [] };
    private readonly Dictionary<string, HashSet<string>> serviceStandbys = new() { ["GOOGLE"] = [], ["AI"] = [] };
    private string? missing1, missing2;
    private readonly HashSet<string> missed = [];
    private DateTime nextCommonCheck;
    private Task? scanJob;
    private CancellationTokenSource? scanStop;
    private volatile bool scanning;
    private int remaining, testing;
    private readonly SpeedMeasurement.ProbeBudget backgroundBudget = new();

    private int Diversity(Line line, Line? current)
    {
        if (current == null) return 0;
        var entry = entrySamples.GetValueOrDefault(line.Id);
        var exit = exitAddresses.GetValueOrDefault(line.Id);
        return (!string.IsNullOrEmpty(entry) && entry == entrySamples.GetValueOrDefault(current.Id) ? 1 : 0) +
            (!string.IsNullOrEmpty(exit) && exit == exitAddresses.GetValueOrDefault(current.Id) ? 2 : 0);
    }

    private async Task<bool> RoutesReadyAsync(CoreProcess current, CancellationToken token)
    {
        if (routePaused || active == null || excluded.Contains(active)) return false;
        var targets = ServiceKeys().Select(key => ServiceLine(key, lines, excluded)).Prepend(active).Distinct();
        foreach (var id in targets)
        {
            if (id == null || !lines.Any(l => l.Id == id && !l.IsNotice)) return false;
            if (current == core && routeQuality.GetValueOrDefault(id)?.Ready(DateTime.UtcNow) == true) continue;
            if (await RouteDelayAsync(current, id, token).ConfigureAwait(false) <= 0) return false;
        }
        return true;
    }

    // Limit startup work. A restored selection gets priority over faster unverified alternatives.
    private async Task<string> WarmAsync(CoreProcess current, Line[] pool, HashSet<string> rejected,
        string primary, bool restoring, bool requireReady, CancellationToken token,
        Dictionary<string, int>? staged = null)
    {
        var choices = pool.Where(l => !l.IsNotice && !rejected.Contains(l.Id)).ToArray();
        var services = ServiceKeys().ToArray();
        var wanted = services.Select(k => ServiceLine(k, pool, rejected)).Prepend(primary).OfType<string>().ToArray();
        var priority = wanted.Concat(choices.Where(l => l.Id == preferredBackup || l.Id == secondaryBackup ||
            standbySignatures.Contains(l.Identity)).Select(l => l.Id));
        var candidates = priority.Concat(services.Append("MAIN").SelectMany(k => choices
            .Where(l => l.Region == (k == "MAIN" ? traffic.Region : ServiceRegion(k))).Take(3).Select(l => l.Id)))
            .Concat(choices.DistinctBy(l => l.Region).Select(l => l.Id)).Concat(choices.Select(l => l.Id))
            .Distinct().Take(36).ToArray();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(9));
        var samples = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var parallel = restoring ? 2 : probeParallel;
        try
        {
            await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = limit.Token },
                async (id, ct) =>
                {
                    if (samples.Count >= 4 && wanted.All(key => samples.GetValueOrDefault(key) > 0)) return;
                    samples[id] = await RouteDelayAsync(current, id, ct).ConfigureAwait(false);
                    if (wanted.All(key => samples.GetValueOrDefault(key) > 0) && !ct.IsCancellationRequested)
                        limit.CancelAfter(TimeSpan.FromSeconds(1));
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        string? Pick(string? preferred, string region)
        {
            if (preferred != null && samples.GetValueOrDefault(preferred) > 0) return preferred;
            return choices.Where(l => (!traffic.Strict || region.Length == 0 || l.Region == region) &&
                samples.GetValueOrDefault(l.Id) > 0).OrderByDescending(l => l.Region == region)
                .ThenByDescending(l => exitJournal.GetValueOrDefault(l.Identity)?.Score ?? 0)
                .ThenBy(l => samples[l.Id]).FirstOrDefault()?.Id;
        }
        var best = Pick(primary, traffic.Region);
        if (pinned == primary && best != primary) best = null;
        if (requireReady && best == null) throw new InvalidDataException("新主线路未通过检测，已保留旧配置。");
        foreach (var key in services)
        {
            var id = Pick(ServiceLine(key, pool, rejected), ServiceRegion(key));
            if (id == null && requireReady) throw new InvalidDataException(key + " 分流线路未通过检测，保留旧配置。");
            if (id == null) continue;
            await current.SelectServiceAsync(key, id, token).ConfigureAwait(false);
            serviceSelections[key] = id;
        }
        foreach (var (id, ms) in samples)
            if (staged != null) staged[id] = ms;
            else if (pool == lines) RecordRoute(id, ms, DateTime.UtcNow);
        return best ?? primary;
    }

    private async Task RescanAsync(JsonElement message)
    {
        if (core is not { } current || speedStop != null || siteStop != null || scanning) { Publish("请先结束当前检测。"); return; }
        var scope = message.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Select(i => i.GetString()).ToHashSet() : null;
        var queue = lines.Where(l => !excluded.Contains(l.Id) && (scope == null || scope.Contains(l.Id)))
            .OrderByDescending(l => Visible?.Contains(l.Id) == true).ToArray();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var revision = generation;
        scanStop = stop;
        scanning = true;
        remaining = queue.Length;
        var budget = new SpeedMeasurement.ProbeBudget(probeParallel);
        var watch = Stopwatch.StartNew();
        Publish();
        try
        {
            for (var i = 0; i < queue.Length;)
            {
                testing = Math.Min(queue.Length - i, ReduceProbes ? 1 : budget.Limit(probeParallel));
                var work = queue.Skip(i).Take(testing).Select(async l =>
                    (l.Id, Ms: await RouteDelayAsync(current, l.Id, stop.Token).ConfigureAwait(false)));
                var results = await Task.WhenAll(work).ConfigureAwait(false);
                await commands.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    if (revision != generation || current != core || speedStop != null) break;
                    foreach (var sample in results)
                    {
                        RecordRoute(sample.Id, sample.Ms, DateTime.UtcNow);
                        budget.Observe(sample.Ms is > 0 and < 1500, probeParallel);
                    }
                    i += testing;
                    remaining -= testing;
                    if (remaining > 0 && watch.ElapsedMilliseconds >= 500) { Publish(); watch.Restart(); }
                }
                finally { commands.Release(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
        { Publish("扫描中断，已保留完成的探测。"); }
        finally { scanStop = null; scanning = false; remaining = testing = 0; Publish(); }
    }
}
