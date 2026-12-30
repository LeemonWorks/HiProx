using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using HiProx.PhaseOne;

if (args is ["--windows-vault", var assembly])
{
    PortableChecks.Windows(assembly);
    return;
}
AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", false);
if (args is ["--verify-isolated-tun" or "--verify-authorized-tun" or "--verify-authorized-tun-crash", var corePath])
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
    // The authorized check is opt-in for a Mac test console: it temporarily captures real routes.
    var crash = args[0] == "--verify-authorized-tun-crash";
    var authorized = crash || args[0] == "--verify-authorized-tun";
    if (authorized && Environment.UserName == "root")
        throw new InvalidOperationException("Run the authorized TUN check from a regular macOS desktop session.");
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(authorized ? 110 : 45));
    var originalRoutes = authorized
        ? await Task.WhenAll(CoreProcess.TunRouteTargets.Select(address => CoreProcess.SystemRouteInterfaceAsync(address, deadline.Token)))
        : null;
    var nodes = new[] { new Dictionary<string, object>
        { ["name"] = "M1", ["type"] = "http", ["server"] = "127.0.0.1", ["port"] = 18081 } };
    var existing = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().Select(n => n.Name).ToHashSet();
    Exception? activationFailure = null;
    try
    {
        await using var current = await CoreProcess.StartAsync(corePath, nodes, deadline.Token, prepareTun: true);
        if (authorized)
        {
            await current.EnableTunAsync(corePath, "M1", "mixed", 1380, 75, deadline.Token, perUse: true);
        }
        else
        {
            var start = new ProcessStartInfo("/usr/bin/sudo") { UseShellExecute = false };
            start.ArgumentList.Add("-n");
            start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(corePath))!, "hiprox-tun"));
            start.ArgumentList.Add(current.TunSocket!);
            start.ArgumentList.Add(current.ProcessId.ToString());
            start.ArgumentList.Add("1380");
            start.ArgumentList.Add("--isolated");
            using var service = Process.Start(start) ?? throw new IOException("service startup failed");
            await current.CompleteTunAsync(service, "M1", "mixed", 1380, 75, deadline.Token);
        }
        Check(current.TunActive, "Core accepted the utun descriptor");
        Check(await current.TunRoutesValidAsync(deadline.Token, isolated: !authorized),
            authorized ? "authorized TUN routes" : "isolated TUN watchdog");
        var device = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Single(n => n.Name.StartsWith("utun") && !existing.Contains(n.Name) &&
                n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == "198.18.0.1")).Name;
        using var interfaceInfo = Process.Start(new ProcessStartInfo("/sbin/ifconfig", device)
            { UseShellExecute = false, RedirectStandardOutput = true })!;
        var info = await interfaceInfo.StandardOutput.ReadToEndAsync(deadline.Token);
        await interfaceInfo.WaitForExitAsync(deadline.Token);
        Check(interfaceInfo.ExitCode == 0 && info.Contains("mtu 1380"), "utun MTU differs from selected MTU");
        Console.WriteLine("PASS: native utun MTU 1380, Core MTU 1380 and UDP timeout 75 verified.");
        Console.WriteLine(authorized
            ? $"PASS: interactive authorization handed off {device}; IPv4 and IPv6 route lookups use this interface."
            : $"PASS: privileged service passed {device} to the unprivileged Core without default routes.");
        if (crash)
        {
            using var child = Process.GetProcessById(current.ProcessId);
            child.Kill();
            await child.WaitForExitAsync(deadline.Token);
            Check(current.Dead, "test Core exited after fault injection");
            Console.WriteLine("PASS: terminated only the test Core after IPv4 and IPv6 routes were active.");
        }
    }
    catch (Exception error) when (authorized)
    {
        activationFailure = error;
        throw;
    }
    finally
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            for (var i = 0; ; i++)
            {
                var lingering = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Any(n => n.Name.StartsWith("utun", StringComparison.Ordinal) && !existing.Contains(n.Name) &&
                        n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == "198.18.0.1"));
                if (!lingering)
                {
                    if (originalRoutes is null) break;
                    var restoredRoutes = await Task.WhenAll(CoreProcess.TunRouteTargets
                        .Select(address => CoreProcess.SystemRouteInterfaceAsync(address, cleanup.Token)));
                    if (originalRoutes.SequenceEqual(restoredRoutes))
                    {
                        Console.WriteLine("PASS: IPv4 and IPv6 route interfaces returned to baseline.");
                        break;
                    }
                }
                if (i == 49) throw new InvalidOperationException("temporary utun or changed routes survived shutdown");
                await Task.Delay(100, cleanup.Token);
            }
            Console.WriteLine("PASS: temporary utun released after Core shutdown.");
        }
        catch (Exception cleanupError) when (activationFailure is not null)
        { throw new AggregateException("TUN activation and rollback verification both failed.", activationFailure, cleanupError); }
    }
    return;
}
if (args is ["--verify-startup-contract"])
{
    Check(!JsonSerializer.IsReflectionEnabledByDefault, "test must run without the JSON reflection resolver");
    await using var empty = new DesktopSession("unused-core");
    string? startup = null;
    empty.Message += message => startup = message;
    await empty.HandleAsync("""{"op":"ready"}""");
    Check(startup is not null, "the initial state must be sent");
    using var json = JsonDocument.Parse(startup!);
    var state = json.RootElement;
    Check(state.GetProperty("generation").GetInt32() == 1, "initial state generation");
    Check(state.GetProperty("dead").GetBoolean(), "initial state does not start the Core");
    Check(state.GetProperty("lines").GetArrayLength() == 0, "initial state has no lines");
    Check(state.GetProperty("settings").GetProperty("LineView").GetString() == "list", "preserve frontend preference field casing");
    Check(state.GetProperty("ui").GetProperty("Layout").GetString() == "route sites mode health", "5.1.2 default home layout");
    Check(state.GetProperty("strategy").GetProperty("Mode").GetString() == "stable" &&
        state.GetProperty("settings").GetProperty("Auto").GetBoolean() &&
        state.GetProperty("ui").GetProperty("Quota").GetInt32() == 15 &&
        state.GetProperty("ui").GetProperty("Days").GetInt32() == 7 &&
        state.GetProperty("ui").GetProperty("TrayRate").GetBoolean(), "Windows 5.1.2 defaults");
    Check(state.GetProperty("speed").GetProperty("queue").ValueKind == JsonValueKind.Null, "empty queue state");
    Console.WriteLine("PASS: initial state contract with the JSON reflection resolver disabled.");
    return;
}

if (args is ["--verify-core-recovery", var recoveryCore])
{
    using var recoveryDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await CheckFailoverAsync(recoveryCore, recoveryDeadline.Token);
    return;
}

var packagedApp = args is ["--verify-packaged-app", var executable] ? executable : null;
if (packagedApp is null && (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--bridge")))
    throw new ArgumentException("Pass a verified Core path, or use --verify-packaged-app with the bundled executable.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(packagedApp is null ? 95 : 125));
await using var first = new LocalProxy(false, timeout.Token);
await using var slow = new LocalProxy(true, timeout.Token);
await using var last = new LocalProxy(false, timeout.Token);
string fixture = $"""
    proxies:
      - name: first
        type: http
        server: 127.0.0.1
        port: {first.Port}
      - name: slow
        type: http
        server: 127.0.0.1
        port: {slow.Port}
      - name: last
        type: http
        server: 127.0.0.1
        port: {last.Port}
    """;
if (packagedApp is not null)
{
    await CheckPackagedApp(packagedApp, fixture, slow, last, timeout.Token);
    return;
}
if (args.Length == 1)
{
    await UpdateChecks.Run();
    await ParityChecks.Run(args[0]);
}
var proxyDriver = new TestSystemProxy();
var lowPower = false;
await using var desktop = new DesktopSession(args[0], new Uri("http://fixture.invalid/probe"), systemProxy: proxyDriver)
{ LowPowerMode = () => lowPower };
if (args.Length == 2)
{
    desktop.Message += Console.WriteLine;
    Console.WriteLine(TestWire.Encode(new { fixture }));
    while (await Console.In.ReadLineAsync(timeout.Token) is { } input)
        await desktop.HandleAsync(input);
    return;
}

var replies = Channel.CreateUnbounded<JsonElement>();
desktop.Message += payload => replies.Writer.TryWrite(TestWire.Parse(payload));
await Send(new { op = "ready" });
var blank = await WaitFor(value => value.TryGetProperty("generation", out _));
var generation = blank.GetProperty("generation").GetInt32();
Check(blank.GetProperty("dead").GetBoolean(), "empty state stays idle");
await Send(new { op = "previewImport", generation, request = 1, items = new[] { new { text = fixture } } });
var preview = await WaitFor(value => Kind(value, "intake") && value.GetProperty("request").GetInt32() == 1);
var data = preview.GetProperty("data");
Check(data.GetProperty("rows").GetArrayLength() == 3, "all three fixture lines parsed");
var token = data.GetProperty("token").GetString();
await Send(new { op = "commitImport", generation, request = 2, token });
var committed = await WaitFor(value => value.TryGetProperty("generation", out var next) && next.GetInt32() > generation);
generation = committed.GetProperty("generation").GetInt32();
Check(committed.GetProperty("lines").GetArrayLength() == 3, "commit exposes imported lines");
await Send(new { op = "commitImport", generation = generation - 1, request = 3, token });
var duplicateRejected = false;
while (replies.Reader.TryRead(out var reply))
    if (Kind(reply, "intake") && reply.GetProperty("request").GetInt32() == 3 &&
        reply.GetProperty("data").TryGetProperty("error", out _)) duplicateRejected = true;
Check(duplicateRejected, "a late commit gets a matching error reply instead of leaving the UI waiting");
Console.WriteLine("PASS: late import confirmation rejected with a matching reply.");
Check(!committed.GetProperty("system").GetBoolean() && !committed.GetProperty("tun").GetBoolean(), "no system capture");
var processId = desktop.CoreProcessId ?? throw new InvalidOperationException("Core did not start");
using var process = Process.GetProcessById(processId);
var mixedPort = committed.GetProperty("port").GetInt32();

await Send(new { op = "settings", generation, interval = 15, parallel = 2, timeout = 5, auto = true, notify = true, warn = true });
await Send(new { op = "speedQueue", generation, ids = new[] { "M1", "M2", "M3" }, quick = true });
await first.Request.Task.WaitAsync(timeout.Token);
await slow.Request.Task.WaitAsync(timeout.Token);
await WaitFor(v => Queue(v, out var q) && q.GetProperty("running").GetBoolean() &&
    q.GetProperty("done").GetInt32() == 2);
Check(first.Reused > 0 && last.Reused > 0, "both quick probes reuse the connection");
await Send(new { op = "speedCancel", generation });
var stopped = await WaitFor(value => Queue(value, out var queue) && queue.GetProperty("cancelled").GetBoolean());
var results = stopped.GetProperty("speed").GetProperty("queue");
var stages = results.GetProperty("stages");
Check(stages.GetProperty("M1").GetString() == "完成", "successful sample kept");
Check(stages.GetProperty("M2").GetString() == "已取消", "in-flight sample cancelled");
Check(stages.GetProperty("M3").GetString() == "完成" && last.Request.Task.IsCompleted, "second worker passed blocked probe");
Console.WriteLine("PASS: two simultaneous probe slots, completion beyond slow line, cancellation preserved both results.");
Check(!process.HasExited && desktop.CoreProcessId == processId, "cancellation keeps proxy alive");

await Send(new { op = "speedResults", generation });
var response = await WaitFor(value => Kind(value, "speedResults"));
Check(response.GetProperty("rows").GetProperty("M1").GetProperty("ms").GetDouble() > 0, "same-run numeric result");
Check(!response.GetProperty("rows").TryGetProperty("M2", out _), "no late sample");

await Send(new { op = "desktop", generation, ui = new { Layout = "traffic route sites" } });
await WaitFor(value => value.TryGetProperty("ui", out var ui) && ui.GetProperty("Layout").GetString() == "traffic route sites");

await Send(new { op = "pin", generation, id = "M3" });
var pinned = await WaitFor(value => RouteIs(value, "M3"));
Check(pinned.GetProperty("pinned").GetString() == "M3", "pin reports the verified selected line");
var beforeBrowsing = last.Requests;
using (var browser = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{mixedPort}") }))
using (var request = new HttpRequestMessage(HttpMethod.Head, "http://fixture.invalid/probe"))
using (var reply = await browser.SendAsync(request, timeout.Token))
{
    Check(reply.StatusCode == HttpStatusCode.NoContent && last.Requests == beforeBrowsing + 1, "mixed proxy routes through the newly selected line");
}
await Send(new { op = "manual", generation, id = "M1" });
var switched = await WaitFor(value => RouteIs(value, "M1"));
Check(switched.GetProperty("pinned").ValueKind == JsonValueKind.Null, "switch clears the previous pin");
Check(switched.GetProperty("strategy").GetProperty("Mode").GetString() == "stable", "switch preserves the selected strategy");
await Send(new { op = "speedHistory", generation, ids = new[] { "M1", "M3" } });
var recent = await WaitFor(v => Kind(v, "speedHistory"));
Check(recent.GetProperty("history").GetArrayLength() == 2, "history of both finished lines");
await VerifyStrategyAsync();
await VerifyUnifiedDelayAsync(args[0], timeout.Token);
await CheckFailoverAsync(args[0], timeout.Token);

await DesktopLifecycleCheck();
Console.WriteLine("PASS: 3 imported lines, real delay and cancellation, home layout, verified pin and switch, process and loopback shutdown.");
await CheckSubscriptionsAndSpeedAsync(args[0], fixture, first, last, timeout.Token);
await CheckSubscriptionRedirectsAsync(fixture, timeout.Token);

async Task VerifyStrategyAsync()
{
    var current = desktop.CurrentCore!;
    var initial = JsonDocument.Parse(await current.Control.GetStringAsync("configs")).RootElement;
    Check(initial.GetProperty("unified-delay").GetBoolean(), "unified-delay enabled at startup");
    var original = JsonDocument.Parse(TestWire.Encode(new { Mode = "performance", ProtectionMinutes = 8, CooldownMinutes = 4,
        RecoverySuccesses = 4, FailoverFailures = 2, MainTimeoutSeconds = 6, BackgroundParallel = 4, Backup1Seconds = 7,
        Backup2Seconds = 13, OrdinarySeconds = 120, KeepAliveSeconds = 25, KeepAliveIdle = 0,
        TcpConcurrent = false, IPv6 = false, SameRegion = true, StopOnExhaustion = true, DownloadMinutes = 60,
        TestUrl = "http://fixture.invalid/probe", AlternateUrl = "https://alternate.invalid/probe",
        Dns = "1.1.1.1", NodeDns = "8.8.8.8", TunStack = "gvisor", Mtu = 1380, UdpTimeout = 75 }));
    await Send(new { op = "strategySave", generation, request = 41, strategy = original.RootElement });
    var reply = await WaitFor(v => Kind(v, "strategyReply"));
    Check(reply.GetProperty("saved").GetBoolean(), reply.GetProperty("error").GetString() ?? "strategy reload");
    var saved = reply.GetProperty("strategy");
    foreach (var field in original.RootElement.EnumerateObject())
        Check(saved.GetProperty(field.Name).ToString() == field.Value.ToString(), $"strategy round trip {field.Name}");
    Check(saved.GetProperty("Port").GetInt32() == 0, "dedicated port value preserved");
    Console.WriteLine($"PASS: {saved.EnumerateObject().Count()} strategy fields round-tripped, including port.");
    Check(!reply.GetProperty("strategy").GetProperty("IPv6").GetBoolean(), "IPv6 setting saved");
    var config = JsonDocument.Parse(await current.Control.GetStringAsync("configs")).RootElement;
    Check(config.GetProperty("unified-delay").GetBoolean() && !config.GetProperty("tcp-concurrent").GetBoolean() &&
        !config.GetProperty("ipv6").GetBoolean() && config.GetProperty("keep-alive-interval").GetInt32() == 25 &&
        config.GetProperty("keep-alive-idle").GetInt32() == 25, "runtime config after strategy save");
    Check(desktop.ProbePeriod(0, 0) == 7 && desktop.ProbePeriod(1, 0) == 13 &&
        desktop.ProbePeriod(2, 2) == 360, "independent backup periods and ordinary backoff");
    Check(desktop.BackgroundLimit == 2, "background limit uses foreground cap");
    lowPower = true;
    Check(desktop.BackgroundLimit == 1 && desktop.ReduceProbes, "low power throttles background work");
    lowPower = false;
    await Send(new { op = "strategySave", generation, request = 42, strategy = new { Mode = "stable", KeepAliveIdle = 2 } });
    Check(!(await WaitFor(v => Kind(v, "strategyReply"))).GetProperty("saved").GetBoolean(), "reject invalid idle");
    await Send(new { op = "strategySave", generation, request = 43, strategy = new { Mode = "stable", KeepAliveSeconds = 0 } });
    Check((await WaitFor(v => Kind(v, "strategyReply"))).GetProperty("saved").GetBoolean(), "reset strategy");
    var reset = JsonDocument.Parse(await current.Control.GetStringAsync("configs")).RootElement;
    Check(reset.GetProperty("keep-alive-idle").GetInt32() == initial.GetProperty("keep-alive-idle").GetInt32() &&
        reset.GetProperty("tcp-concurrent").GetBoolean(), "restore original Core defaults");
    Console.WriteLine("PASS: Core live strategy reload, keep-alive fallback/reset, two standby periods, backoff and low power cap.");
}

static async Task VerifyUnifiedDelayAsync(string executable, CancellationToken token)
{
    // Make the excluded first response longer than scheduler jitter on shared native runners.
    const int initialMs = 800;
    await using var fixture = new LocalProxy(false, token, initialMs);
    var nodes = new[] { new Dictionary<string, object> { ["name"] = "M1", ["type"] = "http",
        ["server"] = "127.0.0.1", ["port"] = fixture.Port } };
    await using var process = await CoreProcess.StartAsync(executable, nodes, token);
    var client = new CoreDelayClient(process.Control);
    var url = new Uri("http://fixture.invalid/probe");
    var reused = await client.MeasureAsync("M1", url, token);
    Check(fixture.Reused == 1, "unified delay requires a second HEAD");
    var off = TestWire.Encode(new { proxies = nodes, rules = new[] { "MATCH,M1" } });
    using var patch = new StringContent(TestWire.Encode(new { payload = off }), Encoding.UTF8, "application/json");
    using var response = await process.Control.PutAsync("configs", patch, token);
    response.EnsureSuccessStatusCode();
    var cold = await client.MeasureAsync("M1", url, token);
    Console.WriteLine($"Unified delay comparison: cold={cold} ms, reused={reused} ms, initial HEADs={fixture.Requests}, repeated HEADs={fixture.Reused}.");
    Check(fixture.Requests == 2 && fixture.Reused == 1 && cold >= initialMs - 5 && reused < initialMs && reused < cold, "cold vs reused response timing");
    Console.WriteLine($"PASS: same Core and fixture with unified delay disabled measured {cold} ms.");
    Console.WriteLine($"PASS: unified delay with {initialMs} ms initial and 12 ms reused response measured {reused} ms.");
}

static async Task CheckFailoverAsync(string executable, CancellationToken token)
{
    await using var primary = new LocalProxy(false, token);
    await using var other = new LocalProxy(false, token);
    await using var standby = new LocalProxy(false, token);
    var yaml = $$"""
        proxies:
          - {name: 香港一, type: http, server: 127.0.0.1, port: {{primary.Port}} }
          - {name: 日本一, type: http, server: 127.0.0.1, port: {{other.Port}} }
          - {name: 香港二, type: http, server: 127.0.0.1, port: {{standby.Port}} }
        """;
    var proxy = new TestSystemProxy();
    var ledger = new MemoryStore();
    var powerSaving = false;
    await using var session = new DesktopSession(executable, new Uri("http://fixture.invalid/probe"),
        downloadFixture: new Uri("http://fixture.invalid/download"), systemProxy: proxy)
        { BudgetStore = ledger, LowPowerMode = () => powerSaving };
    JsonElement state = default;
    string? preview = null;
    session.Message += raw =>
    {
        var value = TestWire.Parse(raw);
        if (Kind(value, "intake") && value.GetProperty("data").TryGetProperty("token", out var ticket))
            preview = ticket.GetString();
        if (value.TryGetProperty("lines", out _)) state = value;
    };
    Task SendLocal(object command) => session.HandleAsync(TestWire.Encode(command));
    await SendLocal(new { op = "ready" });
    await SendLocal(new { op = "previewImport", generation = 1, request = 0,
        items = Enumerable.Repeat(new { text = yaml }, 33).ToArray() });
    Check(preview == null && session.CoreProcessId == null, "33 inputs must not be silently truncated");
    Console.WriteLine("PASS: rejected oversized import batch before starting Core.");
    await SendLocal(new { op = "previewImport", generation = 1, request = 1, items = new[] { new { text = yaml } } });
    Check(preview is not null, "failover fixture imported");
    await SendLocal(new { op = "commitImport", generation = 1, request = 2, token = preview });
    Check(!state.GetProperty("dead").GetBoolean(), "failover Core started");
    var generation = state.GetProperty("generation").GetInt32();
    await SendLocal(new { op = "strategySave", generation, request = 3, strategy = new {
        Mode = "stable", SameRegion = true, StopOnExhaustion = true, FailoverFailures = 1,
        RecoverySuccesses = 2, ProtectionMinutes = 0, CooldownMinutes = 1 } });
    var initialOther = other.Requests;
    var initialStandby = standby.Requests;
    primary.Reject = true;
    await SendLocal(new { op = "backup", generation, id = "M2" });
    Check(state.GetProperty("preferred").ValueKind == JsonValueKind.Null, "reject different region backup");
    var now = DateTime.UtcNow;
    await session.MaintainRoutesAsync(now, token);
    Check(state.GetProperty("paused").GetBoolean() && other.Requests == initialOther && standby.Requests == initialStandby, "pause on exhaustion");
    await SendLocal(new { op = "power", generation });
    Check(proxy.Port == 0 && !state.GetProperty("system").GetBoolean(), "no proxy takeover on paused route");
    Console.WriteLine("PASS: paused route blocked proxy takeover.");
    primary.Reject = false;
    await session.MaintainRoutesAsync(now.AddSeconds(6), token);
    Check(state.GetProperty("paused").GetBoolean(), "wait for two recovery probes");
    await session.MaintainRoutesAsync(now.AddSeconds(12), token);
    Check(!state.GetProperty("paused").GetBoolean(), "original recovered");
    standby.Reject = true;
    await SendLocal(new { op = "backup", generation, id = "M3" });
    Check(state.GetProperty("preferred").ValueKind == JsonValueKind.Null, "unreachable standby rejected");
    standby.Reject = false;
    Console.WriteLine("PASS: unreachable preferred standby rejected before persistence.");
    await SendLocal(new { op = "backup", generation, id = "M3" });
    primary.Reject = true;
    await session.MaintainRoutesAsync(now.AddSeconds(30), token);
    Check(state.GetProperty("active").GetString() == "M3" && other.Requests == initialOther && standby.Reused >= 2,
        "recheck primary and same-region backup before switching");
    primary.Reject = false;
    await session.MaintainRoutesAsync(now.AddSeconds(50), token);
    Check(state.GetProperty("active").GetString() == "M3", "no automatic failback");
    var resetAt = DateTime.UtcNow;
    await session.NetworkChangedAsync(token);
    Check(session.RecoveryUntil >= resetAt.AddSeconds(15) && session.RecoveryUntil <= DateTime.UtcNow.AddSeconds(15),
        "15 second network recovery grace");
    Check(state.GetProperty("active").GetString() == "M3", "verify original selection after network change");
    await SendLocal(new { op = "routing", generation = state.GetProperty("generation").GetInt32(),
        region = "", google = "香港", ai = "香港", strict = true });
    var lost = session.CurrentCore!;
    Check(lost.SitePolicy("www.google.com") == "M1" && lost.SitePolicy("chatgpt.com") == "M1", "services use explicit region");
    await lost.SelectServiceAsync("GOOGLE", "M3", token);
    using (var controller = JsonDocument.Parse(await lost.Control.GetStringAsync("proxies", token)))
    {
        var map = controller.RootElement.GetProperty("proxies");
        Check(map.GetProperty("GOOGLE").GetProperty("now").GetString() == "M3" &&
            map.GetProperty("AI").GetProperty("now").GetString() == "M1", "independent service selectors");
    }
    await lost.SelectServiceAsync("GOOGLE", "M1", token);
    Console.WriteLine("PASS: independent Google and AI Core selectors in the same region.");
    primary.Reject = true;
    await session.MaintainRoutesAsync(DateTime.UtcNow.AddMinutes(2), token);
    Check(lost.SitePolicy("www.google.com") == "M3" && lost.SitePolicy("chatgpt.com") == "M3" &&
        state.GetProperty("aiLine").GetString() == "M3" && state.GetProperty("googleLine").GetString() == "M3",
        "service failover must update Core and displayed selectors");
    Console.WriteLine("PASS: Google and AI service failover retained strict region and matched displayed selectors.");
    await SendLocal(new { op = "power", generation = state.GetProperty("generation").GetInt32() });
    Check(proxy.Port == lost.ProxyPort, "proxy before crash");
    var recoveryPort = lost.ProxyPort;
    var proxyWrites = proxy.SetAttempts;
    var crashRestores = proxy.RestoreAttempts;
    proxy.Deny = true;
    await session.NetworkChangedAsync(token);
    Check(proxy.SetAttempts == proxyWrites && state.GetProperty("system").GetBoolean(),
        "network change must retain an owned proxy without requesting authorization");
    using (var child = Process.GetProcessById(lost.ProcessId))
    {
        child.Kill();
        await child.WaitForExitAsync(token);
    }
    var attempted = await session.RecoverCoreAsync(DateTime.UtcNow, token);
    var replacement = session.CurrentCore!;
    Check(attempted && !replacement.Dead && replacement != lost && state.GetProperty("active").GetString() == "M3",
        "recover dead Core and selected line even when proxy writes are denied");
    var reusedPort = replacement.ProxyPort == recoveryPort;
    Check(state.GetProperty("system").GetBoolean() == reusedPort &&
        proxy.SetAttempts == proxyWrites + (reusedPort ? 0 : 1) && proxy.RestoreAttempts == crashRestores,
        "recovery may request a proxy update only if the local endpoint moved, without a second authorization request");
    proxy.Deny = false;
    if (!reusedPort)
    {
        await SendLocal(new { op = "repairNetwork", generation = state.GetProperty("generation").GetInt32() });
        await SendLocal(new { op = "power", generation = state.GetProperty("generation").GetInt32() });
        Check(proxy.Port == replacement.ProxyPort, "manual repair and re-enable after automatic port fallback");
        proxyWrites = proxy.SetAttempts;
    }
    using var socket = new TcpClient();
    await socket.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
    Console.WriteLine(reusedPort
        ? "PASS: killed fixture Core, reused the proxy endpoint without another authorization."
        : "PASS: killed fixture Core, recovered on a new port and verified manual proxy repair.");
    generation = state.GetProperty("generation").GetInt32();
    await SendLocal(new { op = "strategySave", generation, request = 43, strategy = new { Mode = "stable", DownloadMinutes = 60 } });
    await SendLocal(new { op = "speedBudget", generation, source = "Cloudflare", mib = 1, autoBudgetMiB = 1 });
    await SendLocal(new { op = "manual", generation, id = "M3" });
    session.ConsiderScheduledDownload(DateTime.UtcNow.AddMinutes(-61));
    session.ConsiderScheduledDownload(DateTime.UtcNow);
    Check(ledger.Data == null && session.RecoveryUntil > DateTime.UtcNow, "recovery grace must defer automatic downloads");
    powerSaving = true;
    session.ConsiderScheduledDownload(session.RecoveryUntil);
    Check(ledger.Data == null, "low power must defer scheduled downloads before reservation");
    powerSaving = false;
    var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    session.Message += raw =>
    {
        var message = TestWire.Parse(raw);
        if (Queue(message, out var queue) && queue.GetProperty("automatic").GetBoolean() && !queue.GetProperty("running").GetBoolean())
            finished.TrySetResult();
    };
    session.ConsiderScheduledDownload(session.RecoveryUntil);
    await finished.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
    Check(standby.DownloadRequests == 1 && ledger.Data!["used"]!.GetValue<long>() == 1048576,
        "one automatic download actually reached selected line and settled to wire bytes");
    Console.WriteLine("PASS: low power deferred scheduled work, one real automatic download verified and charged.");
    proxy.ExternalChange = true;
    proxy.Deny = true;
    var restoreAttempts = proxy.RestoreAttempts;
    await session.NetworkChangedAsync(token);
    Check(!state.GetProperty("system").GetBoolean() && proxy.RestoreAttempts == restoreAttempts + 1,
        "lost proxy ownership must be released even when cleanup authorization is denied");
    await session.NetworkChangedAsync(token);
    Check(proxy.RestoreAttempts == restoreAttempts + 1 && proxy.SetAttempts == proxyWrites,
        "later network notifications must not repeat denied proxy cleanup");
    proxy.Deny = false;
    await SendLocal(new { op = "repairNetwork", generation = state.GetProperty("generation").GetInt32() });
    Check(proxy.RestoreAttempts == restoreAttempts + 2 && proxy.Port == 0,
        "explicit network repair must retry pending proxy cleanup");
    Console.WriteLine("PASS: wake avoids redundant proxy writes; denied cleanup waits for explicit repair.");

    // Force automatic-port recovery with the old endpoint held by a different process.
    proxy.ExternalChange = false;
    var prior = session.CurrentCore!;
    recoveryPort = RandomNumberGenerator.GetInt32(20000, 45000);
    await prior.ChangePortAsync(recoveryPort, "M3", token);
    await SendLocal(new { op = "power", generation = state.GetProperty("generation").GetInt32() });
    Check(proxy.Port == recoveryPort, "proxy before occupied-port recovery");
    using (var child = Process.GetProcessById(prior.ProcessId))
    {
        child.Kill();
        await child.WaitForExitAsync(token);
    }
    // Process exit notification can precede the operating system releasing its bound sockets.
    using var occupied = new UdpClient(AddressFamily.InterNetwork);
    for (var attempt = 0; ; attempt++)
    {
        try { occupied.Client.Bind(new IPEndPoint(IPAddress.Loopback, recoveryPort)); break; }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressAlreadyInUse && attempt < 19)
        { await Task.Delay(50, token); }
    }
    proxyWrites = proxy.SetAttempts;
    restoreAttempts = proxy.RestoreAttempts;
    proxy.Deny = true;
    await session.RecoverCoreAsync(DateTime.UtcNow.AddSeconds(13), token);
    Check(session.CurrentCore is { Dead: false } recovered && recovered.ProxyPort != recoveryPort &&
        !state.GetProperty("system").GetBoolean() && proxy.SetAttempts == proxyWrites + 1 &&
        proxy.RestoreAttempts == restoreAttempts, "denied proxy update must keep recovered Core, without a second authorization");
    proxy.Deny = false;
    await SendLocal(new { op = "repairNetwork", generation = state.GetProperty("generation").GetInt32() });
    Check(proxy.Port == 0 && proxy.RestoreAttempts == restoreAttempts + 1, "explicit repair after denied proxy update");
    Console.WriteLine("PASS: occupied-port recovery retains the new Core after proxy denial and defers cleanup.");
    var unresponsive = session.CurrentCore!;
    var fixedPort = unresponsive.ProxyPort;
    await SendLocal(new { op = "localPortSave", generation = state.GetProperty("generation").GetInt32(), port = fixedPort, request = 46 });
    Check(state.GetProperty("strategy").GetProperty("Port").GetInt32() == fixedPort, "fixed port saved before recovery");
    await SendLocal(new { op = "power", generation = state.GetProperty("generation").GetInt32() });
    Check(proxy.Port == fixedPort, "proxy bound to fixed port before control channel failure");
    proxyWrites = proxy.SetAttempts;
    restoreAttempts = proxy.RestoreAttempts;
    proxy.Deny = true;
    // Simulate exhaustion of control API retries while the Core still holds the proxy listener.
    typeof(DesktopSession).GetField("controlFailures", System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.NonPublic)!.SetValue(session, 4);
    try { await session.RecoverCoreAsync(DateTime.UtcNow.AddSeconds(26), token); }
    finally { proxy.Deny = false; }
    Check(session.CurrentCore is { Dead: false } fixedCore && fixedCore != unresponsive &&
        fixedCore.ProxyPort == fixedPort && state.GetProperty("system").GetBoolean() &&
        proxy.Port == fixedPort && proxy.SetAttempts == proxyWrites && proxy.RestoreAttempts == restoreAttempts,
        "an unresponsive Core with a fixed listener must recover without another proxy authorization");
    using var fixedSocket = new TcpClient();
    await fixedSocket.ConnectAsync(IPAddress.Loopback, fixedPort, token);
    Console.WriteLine("PASS: fixed listener recovered after control failures without another system proxy authorization.");
    Console.WriteLine("PASS: strict same-region backup, exhaustion pause, consecutive recovery, verified failover and network-change retention.");
}

async Task DesktopLifecycleCheck()
{
    using (var probe = new TcpClient())
        await probe.ConnectAsync(IPAddress.Loopback, mixedPort, timeout.Token);

    await Send(new { op = "stability", id = "M1", request = 42, generation });
    var report = await WaitFor(value => Kind(value, "lineReport"));
    Check(report.GetProperty("id").GetString() == "M1", "local stability report");
    proxyDriver.Deny = true;
    await Send(new { op = "power", generation });
    var denied = await WaitFor(value => value.TryGetProperty("notice", out var text) &&
        text.GetString()?.Contains("授权") == true);
    Check(!denied.GetProperty("system").GetBoolean() && proxyDriver.Port == 0 &&
        proxyDriver.ServiceApprovalAttempts == 1, "manual enable may request approval, but denial keeps the proxy off");
    using (var occupied = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
    {
        var unavailable = ((IPEndPoint)occupied.Client.LocalEndPoint!).Port;
        if (unavailable != mixedPort)
        {
            await Send(new { op = "localPortCheck", generation, request = 60, port = unavailable });
            var check = await WaitFor(value => Kind(value, "localPortReply"));
            Check(check.GetProperty("error").ValueKind == JsonValueKind.String, "UDP-only conflict is rejected");
        }
    }
    string? copied = null;
    desktop.CopyRequested += value => copied = value;
    await Send(new { op = "copyRuntimePort", generation, port = mixedPort });
    Check(copied == $"127.0.0.1:{mixedPort}", "copy proxy after denial");
    proxyDriver.Deny = false;
    await Send(new { op = "power", generation });
    Check(proxyDriver.Port == mixedPort && proxyDriver.ServiceApprovalAttempts == 2,
        "confirmed manual enable reaches the live mixed port through the authorization-capable operation");
    await Send(new { op = "nodeShare", generation, id = "M1", request = 61 });
    var share = await WaitFor(v => Kind(v, "intake") && v.GetProperty("request").GetInt32() == 61);
    Check(share.GetProperty("data").GetProperty("qr").GetString()!.StartsWith("iVBOR"), "node PNG QR");
    await Send(new { op = "nodeDelete", generation, id = "M2", request = 62 });
    var reduced = await WaitFor(v => v.TryGetProperty("generation", out var g) && g.GetInt32() > generation);
    generation = reduced.GetProperty("generation").GetInt32();
    Check(reduced.GetProperty("lines").GetArrayLength() == 2 && desktop.CoreProcessId == processId &&
        mixedPort == proxyDriver.Port, "hot reload keeps original system proxy and Core");
    await Send(new { op = "monitorView", active = true });
    await WaitFor(value => value.TryGetProperty("monitor", out var view) && view.GetProperty("fresh").GetBoolean());
    await Send(new { op = "monitorStats", generation, request = 90, days = 7, key = "" });
    var stats = await WaitFor(value => value.TryGetProperty("monitor", out var view) && view.GetProperty("stats").GetProperty("request").GetInt32() == 90);
    Check(stats.GetProperty("monitor").GetProperty("stats").GetProperty("points").GetArrayLength() == 28, "7 day monitor bins");
    var epoch = stats.GetProperty("monitor").GetProperty("epoch").GetInt32();
    await Task.Delay(TimeSpan.FromMilliseconds(5100), timeout.Token);
    await Send(new { op = "monitorRule", generation, epoch, id = Guid.NewGuid().ToString(), type = "DOMAIN", action = "DIRECT" });
    await WaitFor(v => v.TryGetProperty("notice", out var text) && text.GetString()?.Contains("快照已过期") == true);
    await Send(new { op = "monitorView", active = false });
    Console.WriteLine("PASS: expired monitor epoch rejected after five seconds.");
    await Send(new { op = "rescan", generation, ids = new[] { "M1" } });
    await WaitFor(v => v.TryGetProperty("scanning", out var scanning) && scanning.GetBoolean());
    await WaitFor(v => v.TryGetProperty("scanning", out var scanning) && !scanning.GetBoolean() &&
        v.GetProperty("remaining").GetInt32() == 0 && v.GetProperty("active").GetString() == "M1");
    Console.WriteLine("PASS: scoped rescan preserved active selection and cleared pending counters.");
    await Send(new { op = "filters", generation, keywords = "last", exclude = Array.Empty<string>() });
    await WaitFor(value => value.TryGetProperty("lines", out var rows) && rows.GetArrayLength() == 2 && rows[1].GetProperty("excluded").GetBoolean());
    Console.WriteLine("PASS: PNG QR, live node replacement, port copy, monitor and line filters.");
    proxyDriver.Deny = true;
    try
    {
        await desktop.DisposeAsync();
        throw new InvalidOperationException("unexpected shutdown after denial");
    }
    catch (UnauthorizedAccessException) { }
    Check(!process.HasExited, "proxy is still live after failed shutdown");
    proxyDriver.Deny = false;
    await Send(new { op = "power", generation });
    Check(proxyDriver.Port == 0, "failed shutdown is recoverable");
    await Send(new { op = "power", generation });
    await desktop.DisposeAsync();
    Check(proxyDriver.Port == 0, "proxy restored on exit");
    Console.WriteLine("PASS: simulated system proxy denial, enable, failed exit, retry and cleanup.");
    await process.WaitForExitAsync(timeout.Token);
    using var after = new TcpClient();
    try
    {
        await after.ConnectAsync(IPAddress.Loopback, mixedPort, timeout.Token);
        throw new InvalidOperationException("Core proxy still listening after disposal");
    }
    catch (SocketException) { }
}

Task Send(object command) => desktop.HandleAsync(TestWire.Encode(command));

async Task<JsonElement> WaitFor(Func<JsonElement, bool> predicate)
{
    while (true)
    {
        var value = await replies.Reader.ReadAsync(timeout.Token);
        if (predicate(value)) return value;
        if (Kind(value, "intake") && value.GetProperty("data").TryGetProperty("error", out var failure))
            throw new InvalidOperationException(failure.GetString());
    }
}

static bool Kind(JsonElement value, string kind) =>
    value.TryGetProperty("kind", out var property) && property.GetString() == kind;

static bool RouteIs(JsonElement value, string id) =>
    value.TryGetProperty("active", out var active) && active.GetString() == id;

static bool Queue(JsonElement value, out JsonElement queue)
{
    queue = default;
    return value.TryGetProperty("speed", out var speed) && speed.TryGetProperty("queue", out queue) && queue.ValueKind == JsonValueKind.Object;
}

static void Check(bool value, string description)
{
    if (!value) throw new InvalidOperationException(description);
}

static async Task CheckPackagedApp(string executable, string yaml, LocalProxy slow, LocalProxy last, CancellationToken token)
{
    if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Packaged AppKit testing needs macOS");
    var temp = Directory.CreateTempSubdirectory("hiprox-packaged-test-");
    var fixture = Path.Combine(temp.FullName, "fixture.yaml");
    using var stopMarker = CancellationTokenSource.CreateLinkedTokenSource(token);
    var marker = MarkSlowRequestAsync(slow, fixture + ".slow", stopMarker.Token);
    try
    {
        await File.WriteAllTextAsync(fixture, yaml, token);
        await File.WriteAllBytesAsync(fixture + ".key", RandomNumberGenerator.GetBytes(32), token);
        var output = await RunPackagedProcessAsync(executable, "--verify-packaged-flow", fixture, token);
        foreach (var evidence in new[] { "empty home rendered", "imported three synthetic lines",
                     "cancelled an in-flight Core probe", "ran Smart download", "status menu reopened" })
            Check(output.Contains(evidence, StringComparison.Ordinal), "Missing packaged-app evidence: " + evidence);
        Check(last.Reused > 0, "packaged Core performed a second HEAD on the same connection");
        await CheckPackagedShutdownAsync(output, token);
        var restored = await RunPackagedProcessAsync(executable, "--verify-packaged-restore", fixture, token);
        Check(restored.Contains("restarted with three persisted lines and the saved favorite", StringComparison.Ordinal), "Missing packaged restart evidence");
        await CheckPackagedShutdownAsync(restored, token);
        Console.WriteLine("PASS: packaged app quit through its AppKit menu; Core PID and loopback listener are gone.");
    }
    finally
    {
        stopMarker.Cancel();
        try { await marker; }
        catch (OperationCanceledException) when (stopMarker.IsCancellationRequested) { }
        File.Delete(fixture + ".slow");
        File.Delete(fixture + ".profile");
        File.Delete(fixture + ".key");
        File.Delete(fixture);
        temp.Delete();
    }
}

static async Task<string> RunPackagedProcessAsync(string executable, string mode, string fixture, CancellationToken token)
{
    var start = new ProcessStartInfo(Path.GetFullPath(executable))
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
    };
    start.ArgumentList.Add(mode);
    start.ArgumentList.Add(fixture);
    using var app = Process.Start(start) ?? throw new InvalidOperationException("Could not launch packaged app");
    var stdout = app.StandardOutput.ReadToEndAsync();
    var stderr = app.StandardError.ReadToEndAsync();
    try { await app.WaitForExitAsync(token); }
    catch (OperationCanceledException)
    {
        if (!app.HasExited) app.Kill(entireProcessTree: true);
        await app.WaitForExitAsync();
        throw;
    }
    finally
    {
        Console.Write(await stdout);
        Console.Error.Write(await stderr);
    }
    Check(app.ExitCode == 0, $"Packaged app exited with code {app.ExitCode} in {mode}");
    return await stdout;
}

static async Task CheckPackagedShutdownAsync(string output, CancellationToken token)
{
    var identity = output.Split('\n').Single(line => line.StartsWith("Core evidence: ", StringComparison.Ordinal))
        .Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var pid = int.Parse(identity[2]);
    var port = int.Parse(identity[3]);
    try
    {
        using var core = Process.GetProcessById(pid);
        Check(core.HasExited, "Core survived the application menu's quit action");
    }
    catch (ArgumentException) { /* PID no longer exists. */ }
    using var probe = new TcpClient();
    try
    {
        await probe.ConnectAsync(IPAddress.Loopback, port, token);
        throw new InvalidOperationException("Core still listens on the mixed port after application exit");
    }
    catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused) { }
}

static async Task MarkSlowRequestAsync(LocalProxy slow, string path, CancellationToken token)
{
    await slow.Request.Task.WaitAsync(token);
    await File.WriteAllTextAsync(path, "started", token);
}

static async Task CheckSubscriptionsAndSpeedAsync(string core, string fixture, LocalProxy first, LocalProxy last, CancellationToken token)
{
    var temp = Directory.CreateTempSubdirectory("hiprox-profile-test-");
    var profilePath = Path.Combine(temp.FullName, "profile.bin");
    var key = RandomNumberGenerator.GetBytes(32);
    var store = new EncryptedProfileStore(profilePath, _ => key.ToArray());
    var subscription = "https://subscriber.example.invalid/feed";
    var phase = 0;
    int requests = 0;
    HttpMessageHandler Transport(int port) => new FixtureTransport(request =>
    {
        Check(port == 0 && request.RequestUri?.Scheme == "https", "HTTPS subscription must use explicitly selected direct route");
        Check(request.Headers.UserAgent.ToString() == "HiProx-Fixture/1", "configured User-Agent carried into subscription request");
        Check(request.Headers.TryGetValues("X-Fixture", out var header) && header.Single() == "test-only", "header carried");
        requests++;
        var body = phase == 0 ? fixture :
            phase == 2 ? fixture.Replace("name: first", "name: renamed").Replace("name: last", "name: renamed-last") :
            phase == 3 ? fixture.Replace("name: first", "name: renamed").Replace("name: last", "name: renamed-last")
                .Replace("port: " + first.Port, "port: 1") : "proxies:\n  - {name: retained, type: http, server: 127.0.0.1, port: " + first.Port + "}\n";
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        response.Headers.TryAddWithoutValidation("subscription-name", "Test Source");
        return response;
    });
    try
    {
        var target = new Uri("http://fixture.invalid/probe");
        var download = new Uri("http://fixture.invalid/download");
        string? pin;
        int pinnedGeneration;
        await using (var loaded = new DesktopSession(core, target, store, Transport, download))
        {
            var messages = Channel.CreateUnbounded<JsonElement>();
            loaded.Message += json => messages.Writer.TryWrite(TestWire.Parse(json));
            Task Command(object value) => loaded.HandleAsync(TestWire.Encode(value));
            async Task<JsonElement> Until(Func<JsonElement, bool> predicate)
            {
                while (true)
                {
                    var state = await messages.Reader.ReadAsync(token);
                    if (predicate(state)) return state;
                }
            }
            await Command(new { op = "ready" });
            await Until(state => state.TryGetProperty("generation", out _));
            await Command(new { op = "previewImport", generation = 1, request = 1,
                items = new[] { new { remote = true, text = subscription } },
                download = new { Mode = "direct", UserAgent = "HiProx-Fixture/1", Headers = new Dictionary<string, string> { ["X-Fixture"] = "test-only" } } });
            var preview = (await Until(state => Kind(state, "intake"))).GetProperty("data");
            Check(preview.GetProperty("rows").GetArrayLength() == 3, "HTTPS preview parsed three lines");
            Check(!File.Exists(profilePath), "Preview never writes the profile");
            await Command(new { op = "commitImport", generation = 1, request = 2, token = preview.GetProperty("token").GetString() });
            var state = await Until(value => value.TryGetProperty("generation", out var valueGeneration) && valueGeneration.GetInt32() == 2);
            Check(state.GetProperty("sources")[0].GetProperty("name").GetString() == "Test Source", "source metadata published");
            Check(!state.GetRawText().Contains(subscription), "source URL is not in normal UI state");
            Check(File.ReadAllBytes(profilePath).AsSpan().IndexOf(Encoding.UTF8.GetBytes(subscription)) < 0, "encrypted settings");
            await Command(new { op = "pin", generation = 2, id = "M1" });
            var pinned = await Until(value => value.TryGetProperty("pinned", out var selected) && selected.GetString() == "M1");
            pin = pinned.GetProperty("pinned").GetString();
            pinnedGeneration = pinned.GetProperty("generation").GetInt32();
            await Command(new { op = "favorite", generation = pinnedGeneration, id = "M3" });
            await Command(new { op = "speedBudget", generation = pinnedGeneration, source = "Cloudflare", mib = 2, autoBudgetMiB = 100 });
            var originalDownloads = last.DownloadRequests;
            foreach (var kind in new[] { "smart", "deep", "baseline" })
            {
                await Command(new { op = "speedQueue", generation = pinnedGeneration, ids = new[] { "M3" },
                    smart = kind == "smart", baseline = kind == "baseline", perMiB = 1 });
                await Until(value => Queue(value, out var queue) && queue.GetProperty("running").GetBoolean());
                var finished = await Until(value => Queue(value, out var queue) && !queue.GetProperty("running").GetBoolean() &&
                    queue.GetProperty("done").GetInt32() == 1);
                var queue = finished.GetProperty("speed").GetProperty("queue");
                Check(queue.GetProperty("bytes").GetInt32() == 1024 * 1024, kind + " routed download stays within byte budget");
                Check(finished.GetProperty("active").GetString() == "M1" && finished.GetProperty("pinned").GetString() == "M1",
                    kind + " never changes the main line");
                if (kind != "smart")
                    Check(finished.GetProperty("lines")[2].GetProperty("first").ValueKind == JsonValueKind.Number, kind + " measures first response");
            }
            Check(last.DownloadRequests == originalDownloads + 3 && first.DownloadRequests == 0, "downloads followed each benchmark line");
            phase = 1;
            await Command(new { op = "updateOne", generation = pinnedGeneration, index = 0 });
            var update = (await Until(state => Kind(state, "intake") && state.GetProperty("data").TryGetProperty("subscriptionPreview", out _)))
                .GetProperty("data");
            Check(update.GetProperty("protectedDrop").GetBoolean(), "large subscription drop requires confirmation");
            await Command(new { op = "commitImport", generation = pinnedGeneration, request = 3, token = update.GetProperty("token").GetString() });
            Check((await Until(state => Kind(state, "intake") && state.GetProperty("request").GetInt32() == 3))
                .GetProperty("data").TryGetProperty("error", out _), "unconfirmed drop preserves old cache");
            phase = 2;
            await Command(new { op = "updateOne", generation = pinnedGeneration, index = 0 });
            var rename = (await Until(state => Kind(state, "intake") && state.GetProperty("data").TryGetProperty("subscriptionPreview", out _)))
                .GetProperty("data");
            Check(!rename.GetProperty("protectedDrop").GetBoolean(), "renaming preserves pinned identity");
            await Command(new { op = "commitImport", generation = pinnedGeneration, request = 4, token = rename.GetProperty("token").GetString() });
            var renamed = await Until(state => state.TryGetProperty("lines", out _) && state.GetProperty("generation").GetInt32() > pinnedGeneration);
            pinnedGeneration = renamed.GetProperty("generation").GetInt32();
            Check(renamed.GetProperty("pinned").GetString() == "M1" && renamed.GetProperty("lines")[2].GetProperty("favorite").GetBoolean(),
                "pin and favorite follow configuration through rename");
            phase = 3;
            await Command(new { op = "updateOne", generation = pinnedGeneration, index = 0 });
            var replaced = (await Until(state => Kind(state, "intake") && state.GetProperty("data").TryGetProperty("subscriptionPreview", out _)))
                .GetProperty("data");
            Check(replaced.GetProperty("protectedDrop").GetBoolean(), "same label with different endpoint must not inherit pin");
            Console.WriteLine("PASS: renamed connection retained pin and favorite, different endpoint required confirmation.");
        }
        var cached = new MemoryStore { Data = store.Load() };
        foreach (var blockUdp in new[] { false, true })
        {
            var pair = CoreProcess.ReserveMixedPort(0);
            using var tcp = pair.Tcp;
            using var udp = pair.Udp;
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            if (blockUdp) tcp.Stop();
            else udp.Dispose();
            var protocol = blockUdp ? "UDP" : "TCP";
            cached.Data!["routing"]!["strategy"]!["Port"] = port;
            await using var offline = new DesktopSession(core, target, cached);
            JsonElement state = default;
            offline.Message += json => state = TestWire.Parse(json);
            await offline.HandleAsync("""{"op":"ready"}""");
            Check(offline.CurrentCore == null && state.GetProperty("lines").GetArrayLength() == 3,
                $"busy fixed {protocol} port leaves cache readable");
            if (blockUdp) udp.Dispose();
            else tcp.Stop();
            Check(await offline.StartCachedCoreAsync(DateTime.UtcNow.AddMinutes(2), token) && offline.CurrentCore!.ProxyPort == port,
                $"start cached selection after fixed {protocol} port released");
            Console.WriteLine($"PASS: fixed {protocol} port retained all cached lines, retried on configured port after release.");
        }
        using var vault = new TestVaultFiles(key);
        byte[]? remote = null;
        HttpMessageHandler Dav() => new FixtureTransport(request =>
        {
            Check(request.RequestUri?.Host == "vault.invalid", "WebDAV destination");
            if (request.Method == HttpMethod.Head)
            {
                if (remote is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var head = new HttpResponseMessage(HttpStatusCode.OK);
                head.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"previous\"");
                return head;
            }
            if (request.Method == HttpMethod.Put)
            {
                if (remote is not null)
                {
                    Check(request.Headers.IfMatch.Single().Tag == "\"previous\"", "WebDAV overwrite uses ETag");
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                }
                Check(request.Headers.IfNoneMatch.Single().Tag == "*", "WebDAV conditional creation");
                remote = request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(remote!) };
        });
        await using (var reopened = new DesktopSession(core, target, store, Transport, download) { VaultFiles = vault, VaultTransport = Dav, BudgetStore = new MemoryStore() })
        {
            JsonElement restored = default;
            reopened.Message += json => restored = TestWire.Parse(json);
            await reopened.HandleAsync("""{"op":"ready"}""");
            Check(restored.GetProperty("lines").GetArrayLength() == 3 && !restored.GetProperty("dead").GetBoolean(), "session restored after restart");
            Check(restored.GetProperty("pinned").GetString() == pin && restored.GetProperty("lines")[2].GetProperty("favorite").GetBoolean(),
                "pin and favorites restored");
            Check(restored.GetProperty("speed").GetProperty("budgetMiB").GetInt32() == 2 &&
                restored.GetProperty("lines")[2].GetProperty("bench").GetProperty("history").GetArrayLength() == 1, "three samples aggregated into one UTC day after restart");
            const string secret = "test-only-password";
            async Task<JsonElement> Vault(string op, string password = secret, string? preview = null)
            {
                var request = Guid.NewGuid().ToString("N");
                await reopened.HandleAsync(TestWire.Encode(new { op, request, password, confirmation = password,
                    generation = restored.GetProperty("generation").GetInt32(), token = preview, keep = 5, webDav = true,
                    address = "https://vault.invalid/file.hiprox", user = "", webPassword = "", overwrite = true }));
                var result = restored.GetProperty("vault").GetProperty("result");
                Check(result.GetProperty("request").GetString() == request, "vault request matched");
                return result;
            }
            Check((await Vault("vaultExport")).GetProperty("status").GetString() == "ok", "export encrypted profile");
            var before = reopened.CoreProcessId;
            Check((await Vault("vaultImport", "wrong-password")).GetProperty("status").GetString() == "error",
                "reject wrong backup password");
            Check(reopened.CoreProcessId == before, "password failure preserves live Core");
            await reopened.HandleAsync(TestWire.Encode(new { op = "compact", generation = 1, view = "dense" }));
            var reserved = reopened.ReserveAutoBudget(DateTime.UtcNow);
            var imported = await Vault("vaultImport");
            Check(imported.GetProperty("status").GetString() == "ok", imported.GetProperty("message").GetString()!);
            var previewToken = restored.GetProperty("vault").GetProperty("preview").GetProperty("token").GetString();
            Check(reopened.CoreProcessId == before, "preview leaves active Core untouched");
            var applied = await Vault("vaultRestore", preview: previewToken);
            Check(applied.GetProperty("status").GetString() == "ok", applied.GetProperty("message").GetString()!);
            Check(reserved > 0 && restored.GetProperty("speed").GetProperty("autoUsedBytes").GetInt64() == reserved, "restore cannot refund budget");
            Check(reopened.CoreProcessId != before && restored.GetProperty("lines").GetArrayLength() == 3 &&
                restored.GetProperty("settings").GetProperty("LineView").GetString() != "dense", "restored Core and preferences");
            Check(restored.GetProperty("vault").GetProperty("snapshots").GetArrayLength() > 0, "pre-restore snapshot retained");
            Check((await Vault("vaultOptions")).GetProperty("status").GetString() == "ok", "enable WebDAV");
            Check((await Vault("vaultUpload")).GetProperty("status").GetString() == "ok", "upload to mock WebDAV");
            Check(remote is not null && !Encoding.UTF8.GetString(remote).Contains(subscription), "encrypted remote bytes");
            Check((await Vault("vaultUpload")).GetProperty("status").GetString() == "error", "reject stale remote write");
            Check((await Vault("vaultDownload")).GetProperty("status").GetString() == "ok", "download and preview WebDAV");
            Console.WriteLine("PASS: simulated WebDAV conditional creation, conflict and encrypted download.");
            Console.WriteLine("PASS: encrypted backup, wrong password, preview, live restore, recovery snapshot.");
        }
        Check(requests == 4, "reopening uses cached sources without redownloading");
        Console.WriteLine("PASS: HTTPS preview/confirm/refresh protection; encrypted profile restart, four speed modes, routed budget and history.");
    }
    finally
    {
        CryptographicOperations.ZeroMemory(key);
        File.Delete(profilePath);
        temp.Delete();
    }
}

static async Task CheckSubscriptionRedirectsAsync(string fixture, CancellationToken token)
{
    var redirected = 0;
    HttpMessageHandler Transport(int _) => new FixtureTransport(request =>
    {
        if (request.RequestUri?.Host == "original.example.invalid")
        {
            Check(request.Headers.Contains("X-Fixture"), "custom header reaches the original host");
            return new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("https://secondary.example.invalid/new") }
            };
        }
        redirected++;
        Check(!request.Headers.Contains("X-Fixture"), "cross-origin subscription never shares custom headers");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture) };
    });
    var options = new RemoteSubscriptionOptions(Headers: new Dictionary<string, string> { ["X-Fixture"] = "test-only" });
    const string url = "https://original.example.invalid/feed";
    try
    {
        await RemoteSubscriptions.FetchAsync(url, options, 0, "", token, Transport);
        throw new InvalidOperationException("cross-origin redirect accepted without consent");
    }
    catch (InvalidDataException) { }
    Check(redirected == 0, "disallowed redirect is not requested");
    await RemoteSubscriptions.FetchAsync(url, options with { CrossOrigin = true }, 0, "", token, Transport);
    Check(redirected == 1, "allowed redirect completes once");
    Console.WriteLine("PASS: HTTPS cross-origin subscription redirects and credential isolation.");
}

static class TestWire
{
    private static readonly JsonSerializerOptions Options = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    public static string Encode(object value) => JsonSerializer.Serialize(value, Options);
    public static JsonElement Parse(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}

sealed class FixtureTransport(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(response(request));
    }
}

sealed class LocalProxy : IAsyncDisposable
{
    private readonly TcpListener server = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop;
    private readonly Task run;
    private int requests;
    private int downloadRequests, reused;
    public volatile bool Reject;
    public int Reused => Volatile.Read(ref reused);
    public int Port => ((IPEndPoint)server.LocalEndpoint).Port;
    public int Requests => Volatile.Read(ref requests);
    public int DownloadRequests => Volatile.Read(ref downloadRequests);
    public TaskCompletionSource Request { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LocalProxy(bool slow, CancellationToken token, int initialMs = 100)
    {
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        server.Start();
        run = ServeAsync(slow, initialMs);
    }

    private async Task ServeAsync(bool slow, int initialMs)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(stop.Token);
                try
                {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(stop.Token);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                if (line is null || !line.Contains("fixture.invalid", StringComparison.Ordinal)) continue;
                await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), stop.Token);
                var request = await reader.ReadLineAsync(stop.Token);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                if (request?.StartsWith("GET /download ", StringComparison.Ordinal) == true)
                {
                    Interlocked.Increment(ref downloadRequests);
                    await stream.WriteAsync("HTTP/1.1 206 Partial Content\r\nContent-Type: application/octet-stream\r\nContent-Range: bytes 0-1048575/2097152\r\nContent-Length: 1048576\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    var block = new byte[32768];
                    for (var i = 0; i < 32; i++)
                    {
                        await Task.Delay(8, stop.Token);
                        await stream.WriteAsync(block, stop.Token);
                    }
                    continue;
                }
                if (request is null || !request.StartsWith("HEAD /probe ", StringComparison.Ordinal)) continue;
                Interlocked.Increment(ref requests);
                Request.TrySetResult();
                await Task.Delay(slow ? TimeSpan.FromSeconds(7) : TimeSpan.FromMilliseconds(initialMs), stop.Token);
                    if (Reject)
                    {
                        await stream.WriteAsync("HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stop.Token);
                        continue;
                    }
                    await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: keep-alive\r\n\r\n"u8.ToArray(), stop.Token);
                    if (await reader.ReadLineAsync(stop.Token) is not { } repeat || !repeat.StartsWith("HEAD /probe ")) continue;
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                    Interlocked.Increment(ref reused);
                    await Task.Delay(12, stop.Token);
                    await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                }
                catch (IOException e) when (e.InnerException is SocketException || stop.IsCancellationRequested) { /* A cancelled probe can reset its socket before the first HEAD. */ }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await run;
        server.Stop();
        stop.Dispose();
    }
}

sealed class TestSystemProxy : ISystemProxy
{
    public bool Deny { get; set; }
    public bool ExternalChange { get; set; }
    public int Port { get; private set; }
    public int SetAttempts { get; private set; }
    public int ServiceApprovalAttempts { get; private set; }
    public int RestoreAttempts { get; private set; }
    public bool Owns(int port) => !ExternalChange && Port == port;
    public Task SetAsync(int port, bool allowServiceApproval)
    {
        if (allowServiceApproval) ServiceApprovalAttempts++;
        return SetAsync(port);
    }

    public Task SetAsync(int port)
    {
        SetAttempts++;
        if (Deny) throw new UnauthorizedAccessException();
        Port = port;
        return Task.CompletedTask;
    }

    public Task RestoreAsync()
    {
        RestoreAttempts++;
        if (Deny) throw new UnauthorizedAccessException();
        Port = 0;
        return Task.CompletedTask;
    }
}

sealed class TestVaultFiles(byte[] key) : IVaultFiles, IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("hiprox-vault-integration-").FullName;
    public string ChooseSave(string name) => Path.Combine(Root, "fixture.hiprox");
    public string ChooseOpen(string title) => ChooseSave("");
    public System.Text.Json.Nodes.JsonObject? ReadProfile(string path) =>
        new EncryptedProfileStore(path, _ => key.ToArray()).Load();
    public void WriteProfile(string path, System.Text.Json.Nodes.JsonObject profile) =>
        new EncryptedProfileStore(path, _ => key.ToArray()).Save(profile);
    public byte[] ReadFile(string path) => File.ReadAllBytes(path);
    public void WriteFile(string path, byte[] data) => File.WriteAllBytes(path, data);
    public void Dispose() => Directory.Delete(Root, true);
}
