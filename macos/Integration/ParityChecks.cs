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

    private sealed class KeychainRestrictedStore : IProfileStore
    {
        internal int Reads, Saves;
        internal bool Approved;
        public JsonObject? Load()
        {
            Reads++;
            if (!Approved) throw new ProfileKeychainException("Keychain permission declined");
            return JsonNode.Parse("""
                {"version":1,"sources":[{"key":"test","name":"local","url":"","remark":"","agent":"","usage":"",
                  "options":{"Mode":"auto","UserAgent":"","Headers":{},"CrossOrigin":false}}],
                 "lines":[{"name":"test","id":"M1","source":"test","type":"http",
                  "config":{"name":"M1","server":"node.invalid","port":8080,"type":"http"}}],"favorites":[]}
                """)!.AsObject();
        }
        public void Save(JsonObject profile) => Saves++;
    }

    private static async Task CheckKeychainRetryAsync(string corePath)
    {
        var store = new KeychainRestrictedStore();
        var requests = 0;
        await using var view = new DesktopSession(corePath, new Uri("http://fixture.invalid"), store)
        {
            SafeStart = true,
            CanRetryProfileKeychain = () => !store.Approved,
            RetryProfileKeychain = () =>
            {
                if (++requests == 1) throw new ProfileKeychainException("Keychain permission declined again");
                store.Approved = true;
            }
        };
        JsonElement state = default, intake = default;
        view.Message += raw =>
        {
            var response = TestWire.Parse(raw);
            if (response.TryGetProperty("lines", out _)) state = response;
            if (response.TryGetProperty("kind", out var kind) && kind.GetString() == "intake") intake = response;
        };
        await view.HandleAsync("""{"op":"ready"}""");
        var generation = state.GetProperty("generation").GetInt32();
        await view.HandleAsync("""{"op":"ready"}""");
        await view.HandleAsync($$"""{"op":"speedHistory","generation":{{generation}},"ids":[]}""");
        Require(requests == 0 && store.Reads == 1 && state.GetProperty("lines").GetArrayLength() == 0,
            "opening or refreshing the UI may not retry Keychain permission");
        string Preview(int request) => $$"""
            {"op":"previewImport","generation":{{generation}},"request":{{request}},
             "items":[{"text":"proxies: [{name: sample, type: http, server: 127.0.0.1, port: 28181}]"}]}
            """;
        await view.HandleAsync(Preview(1));
        Require(requests == 1 && store.Reads == 1 && intake.GetProperty("request").GetInt32() == 1 &&
            intake.GetProperty("data").TryGetProperty("error", out _),
            "the original import action gets its own reply if permission is denied");
        await view.HandleAsync(Preview(2));
        Require(requests == 2 && store.Reads == 2 && store.Saves == 0 && state.GetProperty("lines").GetArrayLength() == 1 &&
            intake.GetProperty("request").GetInt32() == 2 &&
            intake.GetProperty("data").GetProperty("rows").GetArrayLength() == 1,
            "an approved retry restores saved lines and continues the original preview without applying it");
        await view.HandleAsync(Preview(3));
        Require(requests == 2, "another operation uses the existing grant");
        Console.WriteLine("PASS: only an operation needing the saved profile prompts again; approval restores the profile and continues the preview.");
    }

    private static async Task CheckLargeProfilesAsync()
    {
        foreach (var count in new[] { 100, 500, 1000, 3000 })
        {
            var origins = JsonNode.Parse("""[{"key":"test","name":"local","url":"","remark":"","agent":"","usage":"","options":{"Mode":"auto","UserAgent":"","Headers":{},"CrossOrigin":false}}]""");
            var nodes = new JsonArray();
            for (int i = 1; i <= count; i++)
                nodes.Add((JsonNode)new JsonObject { ["name"] = $"JP-{i}", ["id"] = $"M{i}", ["source"] = "test", ["type"] = "http",
                    ["config"] = new JsonObject { ["name"] = $"M{i}", ["server"] = $"node-{i}.invalid", ["port"] = 8080, ["type"] = "http" } });
            var store = new MemoryStore { Data = new JsonObject { ["version"] = 1, ["sources"] = origins, ["lines"] = nodes, ["favorites"] = new JsonArray() } };
            await using var view = new DesktopSession("unused", new Uri("http://fixture.invalid"), store) { SafeStart = true };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int size = 0;
            view.Message += raw =>
            {
                var data = TestWire.Parse(raw);
                Require(data.GetProperty("lines").GetArrayLength() == count && data.GetProperty("dead").GetBoolean(), "safe start profile");
                size = System.Text.Encoding.UTF8.GetByteCount(raw);
            };
            await view.HandleAsync("""{"op":"ready"}""");
            Require(size > 0 && view.CoreProcessId == null, "no live traffic in safe mode");
            Console.WriteLine($"PASS: safe mode loaded {count} synthetic lines in {watch.ElapsedMilliseconds} ms, state {size} bytes.");
            if (count != 3000) continue;
            var rows = new JsonArray();
            for (var i = 0; i < 1200; i++)
                rows.Add((JsonNode)new JsonObject { ["metadata"] = new JsonObject(), ["id"] = Guid.NewGuid().ToString(),
                    ["chains"] = new JsonArray("M1"), ["upload"] = 100L, ["download"] = 200L });
            var mapped = view.MonitorRows(rows);
            Require(mapped.Count == 1200 && mapped[1199]?["line"]?.ToString() == "JP-1", "monitor rows");
            Console.WriteLine("PASS: 1200 synthetic connections retained and mapped to node names.");
        }
    }

    internal static async Task Run(string corePath)
    {
        var history = new DnsHistory();
        var ok = new DnsReading("node", "first", 20, 50, "");
        var old = history.Add(ok);
        var other = ok with { Server = "second", Score = old.Score + 5 };
        Require(DnsHistory.Choose([old, other], old.Server, 0) == old.Server, "DNS hysteresis");
        for (int i = 1; i <= 3; i++)
        {
            var failedDns = history.Add(ok with { Error = "timeout" });
            Require(DnsHistory.Choose([failedDns, other], old.Server, history.Failures) ==
                (i < 3 ? old.Server : other.Server), "DNS failover threshold");
        }
        for (var i = 0; i < 12; i++) old = history.Add(ok);
        Require(old.Rate == 100 && old.Failures == 0, "DNS window");
        Console.WriteLine("PASS: DNS score hysteresis, fallback after three failures and rolling 12 samples.");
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
        await CheckKeychainRetryAsync(corePath);
        await CheckLargeProfilesAsync();
        using (var files = new TestVaultFiles(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))
        {
            var vault = new VaultSnapshots(files);
            var cfg = new JsonObject { ["version"] = 1, ["lines"] = new JsonArray(), ["sources"] = new JsonArray() };
            var firstId = vault.Save(cfg, "sources");
            Require(firstId == vault.Save(cfg, "routing") && vault.List().Length == 1, "automatic deduplication");
            vault.Save(cfg, "update");
            Require(vault.List().Length == 2 && vault.List().Any(x => x.Kind == "update"), "update snapshot");
            Require(vault.Prune(1) && vault.List().Single().Kind == "update", "snapshot limit");
        }
        Console.WriteLine("PASS: automatic snapshot deduplication, distinct update recovery and pruning.");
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
