using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using HiProx.PhaseOne;

if (args is ["--verify-startup-contract"])
{
    AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", false);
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
    Check(state.GetProperty("speed").GetProperty("queue").ValueKind == JsonValueKind.Null, "empty queue state");
    Console.WriteLine("PASS: initial state contract with the JSON reflection resolver disabled.");
    return;
}

if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--bridge"))
    throw new ArgumentException("Pass the verified HiProx Core path and optionally --bridge.");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
await using var first = new LocalProxy(false, timeout.Token);
await using var slow = new LocalProxy(true, timeout.Token);
await using var last = new LocalProxy(false, timeout.Token);
await using var desktop = new DesktopSession(args[0], new Uri("http://fixture.invalid/probe"));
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
if (args.Length == 2)
{
    desktop.Message += Console.WriteLine;
    Console.WriteLine(JsonSerializer.Serialize(new { fixture }));
    while (await Console.In.ReadLineAsync(timeout.Token) is { } input)
        await desktop.HandleAsync(input);
    return;
}

var replies = Channel.CreateUnbounded<JsonElement>();
desktop.Message += payload => replies.Writer.TryWrite(JsonSerializer.Deserialize<JsonElement>(payload));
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
Check(!committed.GetProperty("system").GetBoolean() && !committed.GetProperty("tun").GetBoolean(), "no system capture");
var processId = desktop.CoreProcessId ?? throw new InvalidOperationException("Core did not start");
using var process = Process.GetProcessById(processId);
var mixedPort = committed.GetProperty("port").GetInt32();

await Send(new { op = "speedQueue", generation, ids = new[] { "M1", "M2", "M3" }, quick = true });
await first.Request.Task.WaitAsync(timeout.Token);
await slow.Request.Task.WaitAsync(timeout.Token);
await Send(new { op = "speedCancel", generation });
var stopped = await WaitFor(value => Queue(value, out var queue) && queue.GetProperty("cancelled").GetBoolean());
var results = stopped.GetProperty("speed").GetProperty("queue");
var stages = results.GetProperty("stages");
Check(stages.GetProperty("M1").GetString() == "完成", "successful sample kept");
Check(stages.GetProperty("M2").GetString() == "已取消", "in-flight sample cancelled");
Check(stages.GetProperty("M3").GetString() == "已取消" && !last.Request.Task.IsCompleted, "next line never dispatched");
Check(!process.HasExited && desktop.CoreProcessId == processId, "cancellation keeps proxy alive");

await Send(new { op = "speedResults", generation });
var response = await WaitFor(value => Kind(value, "speedResults"));
Check(response.GetProperty("rows").GetProperty("M1").GetProperty("ms").GetInt32() > 0, "same-run numeric result");
Check(!response.GetProperty("rows").TryGetProperty("M2", out _), "no late sample");

await DesktopLifecycleCheck();
Console.WriteLine("PASS: 3 imported lines, real Core proxy delay, in-flight cancellation, retained batch result, process and loopback shutdown.");

async Task DesktopLifecycleCheck()
{
    using (var probe = new TcpClient())
        await probe.ConnectAsync(IPAddress.Loopback, mixedPort, timeout.Token);

    await desktop.DisposeAsync();
    await process.WaitForExitAsync(timeout.Token);
    using var after = new TcpClient();
    try
    {
        await after.ConnectAsync(IPAddress.Loopback, mixedPort, timeout.Token);
        throw new InvalidOperationException("Core proxy still listening after disposal");
    }
    catch (SocketException) { }
}

Task Send(object command) => desktop.HandleAsync(JsonSerializer.Serialize(command));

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

static bool Queue(JsonElement value, out JsonElement queue)
{
    queue = default;
    return value.TryGetProperty("speed", out var speed) && speed.TryGetProperty("queue", out queue) && queue.ValueKind == JsonValueKind.Object;
}

static void Check(bool value, string description)
{
    if (!value) throw new InvalidOperationException(description);
}

sealed class LocalProxy : IAsyncDisposable
{
    private readonly TcpListener server = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop;
    private readonly Task run;
    public int Port => ((IPEndPoint)server.LocalEndpoint).Port;
    public TaskCompletionSource Request { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LocalProxy(bool slow, CancellationToken token)
    {
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        server.Start();
        run = ServeAsync(slow);
    }

    private async Task ServeAsync(bool slow)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(stop.Token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(stop.Token);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                if (line is null || !line.Contains("fixture.invalid", StringComparison.Ordinal)) continue;
                await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), stop.Token);
                var request = await reader.ReadLineAsync(stop.Token);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
                if (request is null || !request.StartsWith("HEAD /probe ", StringComparison.Ordinal)) continue;
                Request.TrySetResult();
                await Task.Delay(slow ? TimeSpan.FromSeconds(7) : TimeSpan.FromMilliseconds(100), stop.Token);
                await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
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
