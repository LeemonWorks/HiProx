using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using HiProx.PhaseOne;

internal sealed class MemoryStore : IProfileStore
{
    internal bool Fail;
    internal JsonObject? Data;
    public JsonObject? Load() => Data?.DeepClone().AsObject();
    public void Save(JsonObject profile)
    {
        if (Fail) throw new IOException("test storage failure");
        Data = profile.DeepClone().AsObject();
    }
}

internal static class ParityChecks
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    internal static async Task Run()
    {
        var time = DateTime.UtcNow;
        var failed = new StabilityRecord { LastFailure = time, RecoveredCount = 4 };
        var restored = DesktopSession.ReadRecord(JsonNode.Parse(DesktopSession.ExitRecord(failed).ToJsonString())!.AsObject());
        Require(!restored.Recovered(time.AddMinutes(15), 15, 5), "cooldown needs all successes");
        restored.Sample(25, time.AddSeconds(10));
        Require(!restored.Recovered(time.AddSeconds(899), 15, 5) && restored.Recovered(time.AddMinutes(15), 15, 5),
            "persisted cooldown needs elapsed time");
        var limits = new SpeedMeasurement.OriginLimits();
        limits.Pause(0, null);
        Require(limits.Cooling(0), "source rate limit");
        limits.Clear();
        Require(!limits.Active, "reset rate limit");
        Console.WriteLine("PASS: persisted cooldown needs both time and consecutive successes, origin limits cleared.");
        var ledger = new MemoryStore();
        var store = new MemoryStore { Fail = true };
        var quality = new MemoryStore();
        bool login = false, acknowledged = false;
        var target = new Uri("http://fixture.invalid/probe");
        var day = DateTime.UtcNow.Date;
        var hour = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600;
        const int cap = 8 * 1024 * 1024;
        await using (var session = new DesktopSession("unused", target, store)
            { BudgetStore = ledger, QualityStore = quality, LoginEnabled = () => login, SetLoginEnabled = value => login = value })
        {
            session.Message += json => acknowledged |= json.Contains("preferencesSaved");
            await session.HandleAsync("""{"op":"ready"}""");
            await session.HandleAsync("""{"op":"settings","generation":1,"boot":true,"interval":30,"parallel":9,"timeout":4}""");
            Require(!login && !acknowledged && store.Data == null, "failed storage must roll back login item");
            await session.HandleAsync("""{"op":"compact","generation":1,"view":"dense"}""");
            store.Fail = false;
            await session.HandleAsync("""{"op":"settings","generation":1,"boot":true,"interval":30,"parallel":9,"timeout":4}""");
            Require(login && acknowledged && store.Data!["layout"]!.GetValue<string>() != "dense", "settings commit and compact rollback");
            Require(session.ReserveAutoBudget(day) == cap && ledger.Data!["used"]!.GetValue<long>() == cap, "precharge");
            session.SampleQuality("a", "example", hour, 21);
            session.SampleQuality("a", "example", hour, 0);
            session.SampleQuality("a", "example", hour, 65);
        }
        var profile = store.Data!;
        profile["autoRefresh"] = false;
        profile["rules"]!["remote"] = JsonNode.Parse("""
            [{"id":"set","name":"test","url":"https://example.invalid/test","enabled":true,
             "action":"DIRECT","updated":"2020-01-01T00:00:00Z","rules":[]}]
            """);
        await using (var next = new DesktopSession("unused", target, store) { BudgetStore = ledger, QualityStore = quality })
        {
            await next.HandleAsync("""{"op":"ready"}""");
            Require(next.DueRule(day) == "set" && next.DueRule(day.AddMinutes(5)) == null &&
                next.DueRule(day.AddHours(1)) == "set", "rule refresh independent of subscriptions and backs off");
            Require(next.ReserveAutoBudget(day) == cap && ledger.Data!["used"]!.GetValue<long>() == 2 * cap, "crash precharge survives restart");
            next.SettleAutoBudget(day, cap, 200);
            Require(ledger.Data!["used"]!.GetValue<long>() == cap + 200, "refund unused bytes");
            for (int i = 0; i < 11; i++) Require(next.ReserveAutoBudget(day) == cap, "per-line budget");
            Require(next.ReserveAutoBudget(day) == cap / 2 - 200 && next.ReserveAutoBudget(day) == 0, "last fractional allowance");
            next.ReserveAutoBudget(day.AddDays(1));
            next.SettleAutoBudget(day, cap, 0);
            Require(next.ReserveAutoBudget(day) == 0 && ledger.Data!["used"]!.GetValue<long>() == cap, "midnight and clock rollback");
            foreach (var (days, count) in new[] { (1,24), (7,28), (30,30) })
            {
                await next.HandleAsync(TestWire.Encode(new { op = "monitorStats", generation = 1, key = "a", days }));
                var stats = next.MonitorStats();
                var points = stats["points"]!.AsArray();
                Require(points.Count == count && points.Sum(row => row!["total"]!.GetValue<int>()) == 3 &&
                    points.Sum(row => row!["ok"]!.GetValue<int>()) == 2 && stats["p50"]!.GetValue<int>() == 40 &&
                    stats["p95"]!.GetValue<int>() == 80 && stats["jitter"]!.GetValue<double>() == 44, "quality bins and jitter");
            }
        }
        try
        {
            DesktopSession.ParseRemoteRules(string.Join("\n", Enumerable.Range(0, 2001).Select(i => $"DOMAIN,a{i}.example")), "DIRECT");
            throw new InvalidOperationException("oversized rule set accepted");
        }
        catch (InvalidDataException error) when (error.Message.Contains("2000")) { }

        const string item = """
            {"id":"5ce08831-e28d-4f10-b8c8-3127583ab354","metadata":{"host":"example.org","network":"tcp",
             "sourceIP":"127.0.0.1","sourcePort":"123","inboundPort":456,"destinationPort":"443"},"chains":["M1","HiProx-Site"]}
            """;
        SiteRoute? Match(string rows) => SiteProbe.Match(TestWire.Parse("{\"connections\":[" + rows + "]}"),
            "example.org", 123, 456, new() { ["M1"] = "first" });
        Require(Match(item)?.Id == "M1" && Match(item + "," + item) is null && Match(item.Replace("456", "457")) is null &&
            Match("null") is null && !SiteProbe.PublicAddress(IPAddress.Loopback), "ambiguous or wrong site routes");
        SiteSample Sample(string id, int code, int ms) => new(id, id, new("example.org", "", ms, code, Route: Match(item)));
        var good = Sample("M1", 200, 100);
        var wrong = Sample("M2", 200, 5);
        Require(SiteProbe.Recommend([wrong, wrong]) is null && SiteProbe.Recommend([good]) is null &&
            SiteProbe.Recommend([good, good, wrong, wrong]) == "M1", "recommendation needs two matched rounds");
        Console.WriteLine("PASS: write failure rollback, independent rules, crash/midnight budget, persisted quality bins and site attribution.");
    }
}
