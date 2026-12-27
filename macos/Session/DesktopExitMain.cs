using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    // Main-line exit observation: same classification rules as the desktop build, driven by the
    // macOS generation counter instead of an engine revision.
    private readonly record struct ExitRouteKey(int Generation, string NodeId);

    private int exitPeriod, exitReset;
    private bool exitBusy, exitDirty;
    private DateTime exitDue, exitSavedAt, nextExitPrune;
    private ExitRouteKey? exitRoute;
    private ExitSample? exitSample, exitPrior;
    private ExitKind exitKind;

    private string PathKey => core is { } process
        ? $"{generation}:{process.ProxyPort}:{active ?? ""}:{(routePaused ? "paused" : "run")}"
        : "0:0:" + (active ?? "");

    private static TimeSpan ExitWindow(int period) => TimeSpan.FromSeconds(period == 0 ? 90 : period + 20);

    private static IPAddress? ExitAddress(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address)) return null;
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static ExitKind ClassifyMainExit(ExitSample? prior, ExitSample sample, bool routeChanged, bool reset, int period)
    {
        if (sample.Address is null) return ExitKind.Failed;
        if (routeChanged) return ExitKind.RouteBaseline;
        if (reset) return ExitKind.Gap;
        if (prior is null) return ExitKind.Baseline;
        var gap = sample.At - prior.At;
        if (prior.Address is null || gap < TimeSpan.Zero || gap > ExitWindow(period)) return ExitKind.Gap;
        if (prior.Address.AddressFamily != sample.Address.AddressFamily) return ExitKind.FamilyChanged;
        return prior.Address.Equals(sample.Address) ? ExitKind.Same : ExitKind.AddressChanged;
    }

    private ExitRouteKey? CurrentExitRoute()
    {
        if (!Connected || core is null || routePaused || importing || active is not { } id) return null;
        if (!lines.Any(line => line.Id == id && !excluded.Contains(id))) return null;
        return new ExitRouteKey(generation, id);
    }

    private void ResetMainExit()
    {
        exitReset++;
        exitSample = null;
        exitPrior = null;
        exitDue = default;
        exitDirty = true;
    }

    private void SetExitPeriod(JsonElement message)
    {
        var seconds = Int(message, "seconds");
        if (seconds is not (0 or 30 or 60 or 120 or 300)) { Publish("主线路出口检测间隔无效。"); return; }
        var previous = exitPeriod;
        exitPeriod = seconds;
        ResetMainExit();
        SaveAndPublish(seconds == 0 ? "主线路出口已改为手动检测。" : "主线路出口自动检测已启用。", () => exitPeriod = previous);
    }

    private async Task ProbeMainExitAsync(CancellationToken token)
    {
        if (exitBusy || disposed || speedStop is not null || siteStop is not null) return;
        var route = CurrentExitRoute();
        if (route is not { } current) { Publish("请先导入并确认主线路可用。"); return; }
        var reset = exitReset;
        var key = PathKey;
        exitBusy = true;
        string? notice = null;
        Publish();
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            stop.CancelAfter(TimeSpan.FromSeconds(9));
            ExitProbe result;
            try
            {
                using var client = await core!.OpenBenchmarkAsync(current.NodeId, stop.Token).ConfigureAwait(false);
                client.MaxResponseContentBufferSize = 16384;
                result = await ReadExitProbeAsync(client, MainExitHost, stop.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                result = new ExitProbe(MainExitHost, "检测失败", 0);
            }
            if (disposed || reset != exitReset || key != PathKey || CurrentExitRoute() != current) return;
            var sample = new ExitSample(DateTime.UtcNow, ExitAddress(result.Ip), result.State, result.Region);
            var hadRoute = exitRoute is not null;
            exitKind = ClassifyMainExit(exitSample, sample, hadRoute && exitRoute != current, hadRoute && exitSample is null, exitPeriod);
            exitPrior = exitSample;
            exitSample = sample;
            exitRoute = current;
            if (sample.Address is not null)
            {
                JournalOf(current.NodeId).Observe(new ExitObservation(sample.At, sample.Ip, sample.Region, "", ""));
                exitDirty = true;
            }
            notice = exitKind switch
            {
                ExitKind.AddressChanged => "主线路同节点同地址族的出口 IP 已变化。",
                ExitKind.FamilyChanged => "主线路出口地址族已切换。",
                ExitKind.Failed => "主线路出口检测未能确认。",
                _ => null
            };
        }
        finally
        {
            exitBusy = false;
            if (reset == exitReset && CurrentExitRoute() == exitRoute)
                exitDue = exitPeriod > 0 ? DateTime.UtcNow.AddSeconds(exitPeriod) : default;
            if (!disposed) Publish(notice);
        }
    }

    private JsonObject MainExitState()
    {
        var route = CurrentExitRoute();
        var sample = route == exitRoute ? exitSample : null;
        var prior = sample is null ? null : exitPrior;
        var elapsed = sample is null ? TimeSpan.Zero : DateTime.UtcNow - sample.At;
        var node = sample is null || route is not { } current
            ? ""
            : lines.FirstOrDefault(line => line.Id == current.NodeId)?.Name ?? "";
        return new JsonObject
        {
            ["period"] = exitPeriod,
            ["running"] = exitBusy,
            ["ready"] = route is not null,
            ["node"] = node,
            ["at"] = JsonNodes.Value(sample?.At),
            ["ip"] = sample?.Ip ?? "",
            ["family"] = sample?.Family ?? "",
            ["state"] = sample?.State ?? (exitRoute is null ? "" : "观测间断"),
            ["region"] = sample?.Region ?? "",
            ["age"] = sample is null ? -1 : (int)Math.Max(0, elapsed.TotalSeconds),
            ["previous"] = prior is null ? null : new JsonObject
            {
                ["at"] = JsonNodes.Value(prior.At), ["ip"] = prior.Ip, ["family"] = prior.Family,
                ["state"] = prior.State, ["region"] = prior.Region
            },
            ["kind"] = sample is null ? (exitRoute is null ? "" : "Gap") : exitKind.ToString(),
            ["stale"] = sample is not null && (elapsed < TimeSpan.Zero || elapsed > ExitWindow(exitPeriod))
        };
    }

    private async Task ExitCommandAsync(string op, JsonElement message)
    {
        try
        {
            switch (op)
            {
                case "mainExit": await ProbeMainExitAsync(lifetime.Token).ConfigureAwait(false); break;
                case "mainPeriod": SetExitPeriod(message); break;
                case "monitor": SetHealthSettings(message); break;
                case "clearHistory": ClearExitHistory(); break;
                case "udp":
                    importing = true;
                    Publish();
                    try { await CheckUdpAsync(message).ConfigureAwait(false); }
                    finally { importing = false; Publish(); }
                    break;
                case "stability": SendLineReport(String(message, "id") ?? "", Int(message, "request"), ""); break;
                case "lookupExit": await LookupExitAsync(message).ConfigureAwait(false); break;
                default: Publish("此操作尚未接入第一阶段开发版。"); break;
            }
        }
        catch (InvalidDataException error) { Publish(error.Message); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidOperationException)
        { Publish("出口检测未能完成，请稍后重试。"); }
    }

    private async Task MaintainExitsAsync(DateTime now, CancellationToken token)
    {
        if (exitSample is not null && CurrentExitRoute() != exitRoute) ResetMainExit();
        CollectExitSamples(now);
        if (exitDirty && now >= exitSavedAt.AddSeconds(60)) FlushExits(now);
        if (core is null || active is null || importing || speedStop is not null || siteStop is not null) return;
        if (Connected && exitPeriod > 0 && now >= exitDue) await ProbeMainExitAsync(token).ConfigureAwait(false);
        if (healthSeconds > 0 && Connected && now >= healthDue)
            await RunHealthAsync(healthFullAt == default || now - healthFullAt >= TimeSpan.FromMinutes(5), token).ConfigureAwait(false);
    }

    private void FlushExits(DateTime now)
    {
        exitSavedAt = now;
        SaveQuality();
        PruneExits(now);
        if (!exitDirty) return;
        exitDirty = false;
        SaveAndPublish(rollback: () => exitDirty = true);
    }

    private void PruneExits(DateTime now)
    {
        if (now < nextExitPrune) return;
        nextExitPrune = now.AddHours(1);
        var live = lines.Select(line => SignatureOf(line.Id)).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in exitJournal.ToArray())
            if (!live.Contains(pair.Key) && pair.Value.LastSeen != default && pair.Value.LastSeen < now.AddDays(-7))
                exitJournal.Remove(pair.Key);
    }

    private void WriteExitState(JsonObject state)
    {
        state["pathKey"] = PathKey;
        state["health"] = HealthState();
        state["mainExit"] = MainExitState();
        state["udp"] = udpReport?.DeepClone();
    }

    private JsonObject SaveExits()
    {
        var book = new JsonObject
        {
            ["day"] = JsonValue.Create(exitBook.Day),
            ["limit"] = exitBook.Limit,
            ["events"] = ExitEvents(),
            ["changes"] = ExitChanges()
        };
        var journal = new JsonObject();
        foreach (var pair in exitJournal) journal[pair.Key] = ExitRecord(pair.Value);
        return new JsonObject
        {
            ["period"] = exitPeriod, ["monitor"] = healthSeconds, ["reference"] = healthReference,
            ["book"] = book, ["journal"] = journal
        };
    }

    private JsonArray ExitEvents()
    {
        var events = new JsonArray();
        foreach (var item in exitBook.Events)
            events.Add((JsonNode)new JsonObject
            {
                ["time"] = JsonValue.Create(item.Time), ["host"] = item.Host, ["ip"] = item.Ip,
                ["region"] = item.Region, ["route"] = item.Route, ["kind"] = item.Kind,
                ["previous"] = item.PreviousIp, ["previousRoute"] = item.PreviousRoute, ["key"] = item.RouteKey
            });
        return events;
    }

    private JsonObject ExitChanges()
    {
        var changes = new JsonObject();
        foreach (var pair in exitBook.Changes) changes[pair.Key] = pair.Value;
        return changes;
    }

    internal static JsonObject ExitRecord(StabilityRecord record)
    {
        var days = new JsonArray();
        foreach (var day in record.Days)
            days.Add((JsonNode)new JsonObject
            {
                ["day"] = JsonValue.Create(day.Day), ["n"] = day.N, ["good"] = day.Good, ["sum"] = day.Sum,
                ["delta"] = day.Delta, ["pairs"] = day.Pairs, ["sites"] = day.Sites,
                ["reached"] = day.Reached, ["observations"] = day.Observations
            });
        var exits = new JsonArray();
        foreach (var exit in record.Exits)
            exits.Add((JsonNode)new JsonObject
            {
                ["at"] = JsonValue.Create(exit.At), ["ip"] = exit.Ip, ["region"] = exit.Region,
                ["provider"] = exit.Provider, ["asn"] = exit.Asn
            });
        var changes = new JsonArray();
        foreach (var change in record.Changes) changes.Add((JsonNode?)JsonValue.Create(change));
        return new JsonObject
        {
            ["days"] = days, ["exits"] = exits, ["changes"] = changes,
            ["seen"] = JsonValue.Create(record.LastSeen), ["recover"] = record.RecoveredCount, ["failure"] = JsonValue.Create(record.LastFailure)
        };
    }

    private void RestoreExits(JsonObject? saved)
    {
        if (saved is null) return;
        try
        {
            var period = Number(saved["period"]);
            exitPeriod = period is 0 or 30 or 60 or 120 or 300 ? period : 0;
            var monitor = Number(saved["monitor"]);
            healthSeconds = monitor is 0 or 15 or 30 or 60 or 120 ? monitor : 30;
            healthReference = saved["reference"]?.GetValue<bool>() ?? false;
            if (saved["book"] is JsonObject book)
            {
                var limit = Number(book["limit"]);
                exitBook.Limit = limit is >= 1 and <= 500 ? limit : ExitHistoryLimit;
                exitBook.Day = Date(book["day"]);
                exitBook.Events.Clear();
                foreach (var item in book["events"] as JsonArray ?? new JsonArray())
                {
                    if (item is not JsonObject row || (row["ip"]?.GetValue<string>() ?? "") is not { Length: > 0 } ip) continue;
                    exitBook.Events.Add(new ExitEvent
                    {
                        Time = Date(row["time"]), Host = Text(row["host"]), Ip = ip, Region = Text(row["region"]),
                        Route = Text(row["route"]), Kind = Text(row["kind"]),
                        PreviousIp = Text(row["previous"]), PreviousRoute = Text(row["previousRoute"]), RouteKey = Text(row["key"])
                    });
                }
                exitBook.Changes.Clear();
                if (book["changes"] is JsonObject changes)
                    foreach (var pair in changes)
                        if (Number(pair.Value) is var count and >= 0) exitBook.Changes[pair.Key] = count;
            }
            exitJournal.Clear();
            if (saved["journal"] is JsonObject journal)
                foreach (var pair in journal)
                    if (pair.Value is JsonObject row && ReadRecord(row) is { } record)
                        exitJournal[pair.Key] = record;
            exitDue = default;
            healthDue = default;
            exitDirty = false;
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or JsonException or ArgumentException)
        {
            throw new InvalidDataException("出口历史读取失败，暂不覆盖原记录。", error);
        }
    }

    internal static StabilityRecord ReadRecord(JsonObject row)
    {
        var record = new StabilityRecord();
        if (row["days"] is JsonArray days)
            foreach (var item in days)
                if (item is JsonObject day)
                    record.Days.Add(new ExitDay
                    {
                        Day = Date(day["day"]), N = Count(day["n"]), Good = Count(day["good"]), Sum = Wide(day["sum"]),
                        Delta = Wide(day["delta"]), Pairs = Count(day["pairs"]), Sites = Count(day["sites"]),
                        Reached = Count(day["reached"]), Observations = Count(day["observations"])
                    });
        if (row["exits"] is JsonArray exits)
            foreach (var item in exits)
                if (item is JsonObject exit && (exit["ip"]?.GetValue<string>() ?? "") is { Length: > 0 } ip &&
                    Date(exit["at"]) is var at && at != default)
                    record.Exits.Add(new ExitObservation(at, ip, Text(exit["region"]), Text(exit["provider"]), Text(exit["asn"])));
        if (row["changes"] is JsonArray changes)
            foreach (var item in changes)
                if (item is JsonValue value && value.TryGetValue<DateTime>(out var change)) record.Changes.Add(change);
        record.LastSeen = Date(row["seen"]);
        record.RecoveredCount = Count(row["recover"]);
        record.LastFailure = Date(row["failure"]);
        record.Refresh(record.LastSeen == default ? DateTime.UtcNow : record.LastSeen);
        return record;
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    private static DateTime Date(JsonNode? node) => node is JsonValue value && value.TryGetValue<DateTime>(out var date) ? date : default;

    private static int Count(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

    private static int Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : -1;

    private static long Wide(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<long>(out var wide) ? wide : value.TryGetValue<int>(out var small) ? small : 0
        : 0;
}
