using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HiProx.PhaseOne;

static class SpeedSmoke
{
    const int MiB = 1024 * 1024;
    static readonly Uri FirstTarget = new("https://first.example/generate_204");
    static readonly Uri DownloadTarget = new("https://download.example/file.bin");
    static int failures;

    static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        await ContractAsync();
        await QuickAsync();
        await QuickFailureAsync();
        await QuickCancellationAsync();
        await SmartAsync();
        await SmartNoResponseAsync();
        await DeepAsync();
        await DeepPartialAsync();
        await FirstFailureAsync();
        await RangeUnsupportedAsync();
        await BadRangeAsync();
        await TruncatedAsync();
        await CeilingAsync();
        await DownloadStatusAsync();
        await RedirectAsync();
        await HtmlAsync();
        await BaselineAsync();
        await DownloadCancellationAsync();
        Console.WriteLine(failures == 0 ? "PASS phase-one speed smoke" : "FAIL phase-one speed smoke (" + failures + ")");
        return failures == 0 ? 0 : 1;
    }

    static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            Console.WriteLine("PASS " + name);
            return;
        }
        failures++;
        Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
    }

    static string Show(SpeedMeasurementResult result) =>
        "delay=" + (result.DelayMs?.ToString("F1") ?? "null") +
        " attempts=" + result.Attempts + " passed=" + result.Passed +
        " first=" + (result.FirstMs?.ToString("F1") ?? "null") +
        " speed=" + (result.Speed?.ToString("F2") ?? "null") +
        " low=" + result.LowConfidence + " bytes=" + result.Bytes +
        " error=" + (result.Error ?? "null");

    static string Requests(StubHandler handler) =>
        string.Join(",", handler.Requests.Select(r => r.Method + " " + r.Uri.AbsolutePath));

    static async Task ContractAsync()
    {
        bool modeRejected = false;
        try
        {
            await SpeedMeasurement.RunAsync((SpeedTestMode)99,
                _ => Task.FromResult(1),
                _ => throw new InvalidOperationException("unexpected"),
                FirstTarget, DownloadTarget, 1, CancellationToken.None);
        }
        catch (ArgumentOutOfRangeException)
        {
            modeRejected = true;
        }
        Check("contract: unknown mode rejected", modeRejected);

        bool budgetRejected = false;
        try
        {
            await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
                _ => Task.FromResult(1),
                _ => throw new InvalidOperationException("unexpected"),
                FirstTarget, DownloadTarget, 0, CancellationToken.None);
        }
        catch (ArgumentOutOfRangeException)
        {
            budgetRejected = true;
        }
        Check("contract: non-positive budget rejected", budgetRejected);

        bool targetRejected = false;
        try
        {
            await SpeedMeasurement.RunAsync(SpeedTestMode.Deep,
                _ => Task.FromResult(1),
                _ => throw new InvalidOperationException("unexpected"),
                null!, DownloadTarget, 1, CancellationToken.None);
        }
        catch (ArgumentNullException)
        {
            targetRejected = true;
        }
        Check("contract: deep requires first target", targetRejected);
    }

    static async Task QuickAsync()
    {
        int calls = 0;
        bool opened = false;
        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Quick,
            _ => { calls++; return Task.FromResult(42); },
            _ => { opened = true; throw new InvalidOperationException("quick must not open"); },
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("quick: one delay sample",
            calls == 1 && result.Attempts == 1 && result.Passed == 1 && result.DelayMs == 42d,
            Show(result));
        Check("quick: delay only, no routed client",
            !opened && result.FirstMs == null && result.Speed == null &&
            result.Bytes == 0 && !result.LowConfidence && result.Error == null,
            Show(result));
    }

    static async Task QuickFailureAsync()
    {
        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Quick,
            _ => Task.FromException<int>(new HttpRequestException("HTTP 503")),
            _ => throw new InvalidOperationException("quick must not open"),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("quick: failure reports no stale value",
            result.Attempts == 1 && result.Passed == 0 && result.DelayMs == null &&
            result.FirstMs == null && result.Speed == null && result.Bytes == 0 &&
            result.Error != null && result.Error.Contains("503"),
            Show(result));
    }

    static async Task QuickCancellationAsync()
    {
        using var stop = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        var task = SpeedMeasurement.RunAsync(SpeedTestMode.Quick,
            async ct =>
            {
                entered.Set();
                await Task.Delay(Timeout.Infinite, ct);
                return 1;
            },
            _ => throw new InvalidOperationException("quick must not open"),
            FirstTarget, DownloadTarget, 8 * MiB, stop.Token);

        if (!entered.Wait(2000))
        {
            Check("quick: cancellation reaches delay probe", false);
            stop.Cancel();
            try { await task; } catch (OperationCanceledException) { }
            return;
        }

        stop.Cancel();
        bool cancelled = false;
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        Check("quick: explicit cancellation propagates", cancelled);
    }

    static async Task SmartAsync()
    {
        var coreHandler = new StubHandler((_, _) => Task.FromResult(DelayJson(42)));
        using var coreHttp = new HttpClient(coreHandler) { BaseAddress = new Uri("http://127.0.0.1:9090") };
        var core = new CoreDelayClient(coreHttp);

        var body = new PacedStream(128 * 1024, 16 * 1024, 10);
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? RangeResponse(body, 128 * 1024, 8 * MiB)
            : new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)));
        var client = new TrackingClient(handler);
        int opens = 0;

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            ct => core.MeasureAsync("Node A", FirstTarget, ct),
            _ => { opens++; return Task.FromResult<HttpClient>(client); },
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: injected core delay",
            result.Attempts == 2 && result.Passed == 2 && result.DelayMs == 42d,
            Show(result));
        Check("smart: agreeing probes stop early",
            coreHandler.Requests.Count == 2 &&
            coreHandler.Requests.All(r => r.Uri.AbsolutePath == "/proxies/Node%20A/delay"),
            Requests(coreHandler));

        Check("smart: no response stage",
            handler.Requests.All(r => r.Method == HttpMethod.Get) &&
            result.FirstMs == null,
            Requests(handler));

        var request = handler.Requests.Count == 1 ? handler.Requests[0] : null;
        Check("smart: routed GET with byte ceiling",
            request != null && request.Uri == DownloadTarget && request.RangeFrom == 0 &&
            request.RangeTo == 8 * MiB - 1 && request.AcceptEncoding == "identity",
            request == null ? "no request" : request.RangeFrom + ".." + request.RangeTo + " " + request.AcceptEncoding);

        Check("smart: download completes",
            result.Bytes == 128 * 1024 && result.Speed > 0 &&
            result.LowConfidence && result.Error == null,
            Show(result));
        Check("smart: routed client disposed", client.Disposed && opens == 1);
    }

    static async Task SmartNoResponseAsync()
    {
        bool opened = false;
        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromException<int>(new HttpRequestException("HTTP 502")),
            _ => { opened = true; throw new InvalidOperationException("must not open"); },
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: no download when delay fails",
            !opened && result.Attempts == 1 && result.Passed == 0 &&
            result.FirstMs == null && result.Speed == null && result.Bytes == 0 &&
            result.Error != null,
            Show(result));
    }

    static async Task DeepAsync()
    {
        int index = 0;
        int[] samples = { 100, 130, 115 };
        var body = new PacedStream(MiB, 64 * 1024, 10);
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : RangeResponse(body, MiB, 8 * MiB)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Deep,
            _ => Task.FromResult(samples[index++]),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("deep: three standard delay samples",
            result.Attempts == 3 && result.Passed == 3 && result.DelayMs == 115d,
            Show(result));
        Check("deep: first response then download",
            handler.Requests.Count == 2 &&
            handler.Requests[0].Method == HttpMethod.Head && handler.Requests[0].Uri == FirstTarget &&
            handler.Requests[1].Method == HttpMethod.Get && handler.Requests[1].Uri == DownloadTarget,
            Requests(handler));
        Check("deep: complete sample",
            result.FirstMs >= 1 && result.Bytes == MiB && result.Speed > 0 &&
            !result.LowConfidence && result.Error == null,
            Show(result));
        Check("deep: routed client disposed", client.Disposed);
    }

    static async Task DeepPartialAsync()
    {
        int index = 0;
        var body = new PacedStream(64 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : RangeResponse(body, 64 * 1024, 8 * MiB)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Deep,
            _ =>
            {
                index++;
                return index == 2
                    ? Task.FromException<int>(new HttpRequestException("HTTP 500"))
                    : Task.FromResult(index == 1 ? 110 : 130);
            },
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("deep: partial delay median",
            result.Attempts == 3 && result.Passed == 2 && result.DelayMs == 120d,
            Show(result));
        Check("deep: partial stages still download",
            result.Speed > 0 && result.Bytes == 64 * 1024 &&
            result.Error != null && result.Error.Contains("2/3"),
            Show(result));
        Check("deep: partial result disposed", client.Disposed);
    }

    static async Task FirstFailureAsync()
    {
        var body = new PacedStream(64 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : RangeResponse(body, 64 * 1024, 8 * MiB)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Deep,
            _ => Task.FromResult(80),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("deep: first failure is partial",
            result.FirstMs == null && result.Speed > 0 && result.Bytes == 64 * 1024 &&
            result.Error != null && result.Error.Contains("首次请求失败"),
            Show(result));
        Check("deep: download continues after first failure",
            handler.Requests.Count == 2 && handler.Requests[1].Method == HttpMethod.Get,
            Requests(handler));
    }

    static async Task RangeUnsupportedAsync()
    {
        var body = new PacedStream(96 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((_, _) => Task.FromResult(FullResponse(body, 96 * 1024)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: accepts 200 without range support",
            result.Speed > 0 && result.Bytes == 96 * 1024 &&
            result.LowConfidence && result.Error == null,
            Show(result));
        Check("smart: range still requested",
            handler.Requests.Count == 1 && handler.Requests[0].RangeFrom == 0,
            Requests(handler));
    }

    static async Task BadRangeAsync()
    {
        var body = new PacedStream(64 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((_, _) => Task.FromResult(BadRangeResponse(body, 64 * 1024, 128 * 1024)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: rejects wrong declared range",
            result.Speed == null && result.Bytes == 0 && result.Error != null,
            Show(result));
        Check("smart: rejected response client disposed", client.Disposed);
    }

    static async Task TruncatedAsync()
    {
        var body = new PacedStream(128 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((_, _) => Task.FromResult(RangeResponse(body, 256 * 1024, 8 * MiB)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: tracks bytes on truncated sample",
            result.Bytes == 128 * 1024 && result.Speed == null &&
            result.LowConfidence && result.Error != null,
            Show(result));
    }

    static async Task CeilingAsync()
    {
        var body = new PacedStream(256 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((_, _) => Task.FromResult(FullResponse(body, 256 * 1024)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 64 * 1024, CancellationToken.None);

        Check("smart: stops at byte ceiling",
            result.Bytes == 64 * 1024 && body.ReadBytes == 64 * 1024 && result.Error == null,
            Show(result) + " read=" + body.ReadBytes);
        Check("smart: capped sample is low confidence", result.LowConfidence, Show(result));
    }

    static async Task DownloadStatusAsync()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: rejects server error",
            result.Speed == null && result.Bytes == 0 &&
            result.Error != null && result.Error.Contains("503"),
            Show(result));
        Check("smart: error response client disposed", client.Disposed);
    }

    static async Task RedirectAsync()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://elsewhere.example/file.bin");
            return Task.FromResult(response);
        });
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: does not follow redirects",
            handler.Requests.Count == 1 && result.Speed == null &&
            result.Bytes == 0 && result.Error != null,
            Show(result));
    }

    static async Task HtmlAsync()
    {
        var body = new PacedStream(1024, 1024, 0);
        var handler = new StubHandler((_, _) => Task.FromResult(FullResponse(body, 1024, "text/html")));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("smart: rejects HTML body",
            result.Speed == null && result.Bytes == 0 && result.Error != null,
            Show(result));
    }

    static async Task BaselineAsync()
    {
        int index = 0;
        var body = new PacedStream(64 * 1024, 16 * 1024, 0);
        var handler = new StubHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : RangeResponse(body, 64 * 1024, 8 * MiB)));
        var client = new TrackingClient(handler);

        var result = await SpeedMeasurement.RunAsync(SpeedTestMode.Baseline,
            _ => Task.FromResult(++index * 10 + 70),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, CancellationToken.None);

        Check("baseline: fixed target standard stages",
            result.Attempts == 3 && result.Passed == 3 && result.DelayMs == 90d &&
            result.FirstMs >= 1 && result.Speed > 0 && result.Bytes == 64 * 1024,
            Show(result));
        Check("baseline: caller target used",
            handler.Requests.Count == 2 && handler.Requests[1].Uri == DownloadTarget,
            Requests(handler));
        Check("baseline: client disposed", client.Disposed);
    }

    static async Task DownloadCancellationAsync()
    {
        using var stop = new CancellationTokenSource();
        var body = new HangStream();
        var handler = new StubHandler((_, _) => Task.FromResult(FullResponse(body, 1024)));
        var client = new TrackingClient(handler);

        var task = SpeedMeasurement.RunAsync(SpeedTestMode.Smart,
            _ => Task.FromResult(42),
            _ => Task.FromResult<HttpClient>(client),
            FirstTarget, DownloadTarget, 8 * MiB, stop.Token);

        try
        {
            await body.Started.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
        }

        stop.Cancel();
        bool cancelled = false;
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        Check("smart: download cancellation propagates", cancelled);
        Check("smart: cancelled client disposed", client.Disposed);
    }

    static HttpResponseMessage DelayJson(int value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"delay\":" + value + "}", Encoding.UTF8, "application/json")
        };

    static HttpResponseMessage RangeResponse(Stream stream, long declared, long total)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new StreamContent(stream)
        };
        response.Content.Headers.ContentLength = declared;
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, declared - 1, total);
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return response;
    }

    static HttpResponseMessage BadRangeResponse(Stream stream, long declared, long total)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new StreamContent(stream)
        };
        response.Content.Headers.ContentLength = declared;
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, declared, total);
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return response;
    }

    static HttpResponseMessage FullResponse(Stream stream, long declared, string mediaType = "application/octet-stream")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stream)
        };
        response.Content.Headers.ContentLength = declared;
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return response;
    }
}

sealed class StubHandler : HttpMessageHandler
{
    readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;
    public readonly List<RequestInfo> Requests = new();

    public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) =>
        this.respond = respond;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RangeItemHeaderValue? range = null;
        var rangeHeader = request.Headers.Range;
        if (rangeHeader is { Ranges.Count: 1 })
            range = rangeHeader.Ranges.First();
        var info = new RequestInfo(
            request.Method,
            request.RequestUri!,
            range?.From,
            range?.To,
            request.Headers.AcceptEncoding.ToString());
        lock (Requests)
            Requests.Add(info);
        return await respond(request, cancellationToken).ConfigureAwait(false);
    }

    public sealed record RequestInfo(HttpMethod Method, Uri Uri, long? RangeFrom, long? RangeTo, string AcceptEncoding);
}

sealed class TrackingClient : HttpClient
{
    public bool Disposed { get; private set; }

    public TrackingClient(HttpMessageHandler handler) : base(handler, disposeHandler: true)
    {
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

sealed class PacedStream : Stream
{
    readonly int actual;
    readonly int chunk;
    readonly int delayMs;
    int read;

    public PacedStream(int actual, int chunk = 16 * 1024, int delayMs = 0)
    {
        this.actual = actual;
        this.chunk = chunk;
        this.delayMs = delayMs;
    }

    public int ReadBytes => Volatile.Read(ref read);
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => actual;
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (read >= actual)
            return 0;
        if (delayMs > 0)
            await Task.Delay(delayMs, cancellationToken);
        int count = Math.Min(Math.Min(chunk, buffer.Length), actual - read);
        buffer.Span[..count].Clear();
        read += count;
        return count;
    }
}

sealed class HangStream : Stream
{
    readonly TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Started => started.Task;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => 0;
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        started.TrySetResult(true);
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }
}
