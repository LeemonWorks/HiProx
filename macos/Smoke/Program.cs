using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HiProx.PhaseOne;

static class Smoke
{
    static int failures;

    static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Imports();
        await CoreApi();
        Console.WriteLine(failures == 0 ? "PASS phase-one smoke" : "FAIL phase-one smoke (" + failures + ")");
        return failures == 0 ? 0 : 1;
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok)
        {
            Console.WriteLine("PASS " + name);
            return;
        }
        failures++;
        Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
    }

    static string Field(Dictionary<string, object> line, string key) =>
        line.TryGetValue(key, out var value) ? value as string : null;

    static string Rows(IEnumerable<(string Id, int? Ms)> rows) =>
        string.Join(",", rows.Select(row => row.Id + "=" + (row.Ms?.ToString() ?? "null")));

    static void Imports()
    {
        const string yaml = """
            # profile-title: phase-one smoke
            proxies:
              - name: 香港 01
                type: ss
                server: hk.example.com
                port: 443
                cipher: aes-128-gcm
                password: "00123"
                udp: true
              - name: 日本 02
                type: vmess
                server: jp.example.com
                port: 443
                uuid: b831381d-6324-4d53-ad4f-8cda48b30811
                cipher: auto
                alterId: 0
            """;
        var yamlResult = SubscriptionImport.Parse(yaml);
        Check("yaml: two lines", yamlResult.Lines.Count == 2, "lines=" + yamlResult.Lines.Count + " errors=" + string.Join("; ", yamlResult.Errors));
        Check("yaml: no errors", yamlResult.Errors.Count == 0, string.Join("; ", yamlResult.Errors));
        var first = yamlResult.Lines.Count > 0 ? yamlResult.Lines[0] : new Dictionary<string, object>();
        Check("yaml: node normalized",
            Field(first, "name") == "香港 01" && Field(first, "type") == "ss" &&
            Field(first, "server") == "hk.example.com" && first.TryGetValue("port", out var yamlPort) && yamlPort is 443,
            Field(first, "name") + "/" + Field(first, "type") + "/" + Field(first, "server") + "/" + first.GetValueOrDefault("port"));

        const string links = """
            trojan://secret@jp.example.com:443?sni=jp.example.com&allowInsecure=1#日本 01
            vless://b831381d-6324-4d53-ad4f-8cda48b30811@hk.example.com:443?encryption=none&security=tls&type=ws&host=hk.example.com&path=%2Fws#香港 02
            """;
        var linkResult = SubscriptionImport.Parse(links);
        Check("links: two lines", linkResult.Lines.Count == 2, "lines=" + linkResult.Lines.Count + " errors=" + string.Join("; ", linkResult.Errors));
        Check("links: no errors", linkResult.Errors.Count == 0, string.Join("; ", linkResult.Errors));
        Check("links: types kept",
            linkResult.Lines.Count == 2 && Field(linkResult.Lines[0], "type") == "trojan" && Field(linkResult.Lines[1], "type") == "vless",
            linkResult.Lines.Count == 2 ? Field(linkResult.Lines[0], "type") + "/" + Field(linkResult.Lines[1], "type") : "missing lines");

        const string mixed = """
            proxies:
              - name: 可用
                type: ss
                server: ok.example.com
                port: 443
                cipher: aes-128-gcm
                password: secret
              - name: 缺密码
                type: ss
                server: bad.example.com
                port: 443
                cipher: aes-128-gcm
            """;
        var mixedResult = SubscriptionImport.Parse(mixed);
        Check("mixed: good line kept", mixedResult.Lines.Count == 1, "lines=" + mixedResult.Lines.Count);
        Check("mixed: failure reported", mixedResult.Errors.Count >= 1, "errors=" + string.Join("; ", mixedResult.Errors));
    }

    static async Task CoreApi()
    {
        var target = new Uri("http://speed.example.com/100mb.bin");
        var handler = new StubHandler().Json(42).Status(HttpStatusCode.ServiceUnavailable);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:9090") };
        var core = new CoreDelayClient(http);

        int delay = await core.MeasureAsync("Node A", target, CancellationToken.None);
        Check("core: delay value", delay == 42, "delay=" + delay);
        const string expected = "/proxies/Node%20A/delay?url=http%3A%2F%2Fspeed.example.com%2F100mb.bin&timeout=3000&strict=1&expected=204";
        Check("core: request shape", handler.Requests.Count == 1 && handler.Requests[0] == expected,
            handler.Requests.Count > 0 ? handler.Requests[0] : "no request");

        bool stale = false;
        try
        {
            int again = await core.MeasureAsync("Node A", target, CancellationToken.None);
            stale = true;
            Console.WriteLine("unexpected sample " + again);
        }
        catch (HttpRequestException)
        {
        }
        Check("core: failure throws, no stale sample", !stale);

        var queueHandler = new StubHandler().Json(55).Status(HttpStatusCode.ServiceUnavailable).Json(77);
        using var queueHttp = new HttpClient(queueHandler) { BaseAddress = new Uri("http://127.0.0.1:9090") };
        var queueCore = new CoreDelayClient(queueHttp);
        var rows = new List<(string Id, int? Ms)>();
        await DelayQueue.RunAsync(new[] { "good", "down", "after" },
            (id, token) => queueCore.MeasureAsync(id, target, token),
            (id, value) => rows.Add((id, value)),
            CancellationToken.None);
        Check("queue: null reported for HTTP failure", Rows(rows) == "good=55,down=null,after=77", Rows(rows));
        Check("queue: one probe at a time", queueHandler.MaxActive == 1, "max=" + queueHandler.MaxActive);

        using var stop = new CancellationTokenSource();
        var cancelHandler = new StubHandler().Json(42).Push(async (_, token) =>
        {
            stop.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        });
        using var cancelHttp = new HttpClient(cancelHandler) { BaseAddress = new Uri("http://127.0.0.1:9090") };
        var cancelCore = new CoreDelayClient(cancelHttp);
        var cancelledRows = new List<(string Id, int? Ms)>();
        var invoked = new List<string>();
        bool cancelled = false;
        try
        {
            await DelayQueue.RunAsync(new[] { "first", "slow", "third" },
                async (id, token) =>
                {
                    invoked.Add(id);
                    return await cancelCore.MeasureAsync(id, target, token);
                },
                (id, value) => cancelledRows.Add((id, value)),
                stop.Token);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        Check("queue: cancellation propagates", cancelled);
        Check("queue: only finished rows reported", Rows(cancelledRows) == "first=42", Rows(cancelledRows));
        Check("queue: no probe after cancellation", string.Join(",", invoked) == "first,slow", string.Join(",", invoked));
    }
}

sealed class StubHandler : HttpMessageHandler
{
    readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> steps = new();
    public readonly List<string> Requests = new();
    int active;
    public int MaxActive { get; private set; }

    public StubHandler Push(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> step)
    {
        steps.Enqueue(step);
        return this;
    }

    public StubHandler Json(int delay) => Push((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"delay\":" + delay + "}", Encoding.UTF8, "application/json")
    }));

    public StubHandler Status(HttpStatusCode code) => Push((_, _) => Task.FromResult(new HttpResponseMessage(code)));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        int now = Interlocked.Increment(ref active);
        if (now > MaxActive) MaxActive = now;
        try
        {
            Requests.Add(request.RequestUri?.PathAndQuery ?? "");
            if (steps.Count == 0) throw new InvalidOperationException("unexpected request");
            return await steps.Dequeue()(request, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref active);
        }
    }
}
