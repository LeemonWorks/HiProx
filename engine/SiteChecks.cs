using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

internal static class SiteChecks
{
    private const string Host = "claude.ai";
    private const string RootUrl = "https://claude.ai/";

    internal static async Task Run()
    {
        (int Code, string State)[] responses =
        [
            (200, "已响应"),
            (204, "已响应"),
            (302, "跳转"),
            (403, "访问受限"),
            (429, "限流"),
            (503, "服务异常")
        ];

        foreach (var (code, state) in responses)
        {
            await Expect(code, state, () =>
            {
                var response = new HttpResponseMessage((HttpStatusCode)code);
                if (code == 302)
                {
                    response.Headers.Location = new Uri("/redirected", UriKind.Relative);
                }

                return Task.FromResult(response);
            });
        }

        await Expect(0, "超时", () =>
            Task.FromException<HttpResponseMessage>(new OperationCanceledException()));
        await Expect(0, "连接失败", () =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException()));

        CheckRoutingPolicy();
        CheckObservedRoute();
        CheckRecommendation();
        await CheckConnect();
        await CheckProxyStages();
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static void CheckRoutingPolicy()
    {
        var prefs = new Pref { AI = "日本", Google = "日本" };
        Require(prefs.SiteHosts.Count == 10 && SiteProbe.Presets.Count > 10
            && !prefs.SiteHosts.Any(SiteProbe.Presets.ContainsKey), "Expanded presets must stay opt-in");
        prefs.Rules = [new("DOMAIN", "www.youtube.com", "DIRECT"), new("PROCESS-NAME", "HiProx.exe", "REJECT")];
        var rules = Engine.BuildRules(prefs);
        Require(SiteProbe.Policy(rules, "www.youtube.com", "hiprox.exe") == "DIRECT", "Preserve rule precedence");
        Require(SiteProbe.Policy(rules, Host, "HiProx.exe") == "REJECT", "Honor the probe process rule");
        Require(SiteProbe.Policy(rules, Host, "other.exe") == "AI", "Route AI domain");
        Require(SiteProbe.Policy(rules, "www.google.com", "other.exe") == "GOOGLE", "Route Google domain");
        Require(SiteProbe.Policy(rules, "example.cn", "other.exe") == "DIRECT", "Identify implicit direct domain");
        Require(SiteProbe.Policy(rules, "example.org", "other.exe") == "MAIN", "Do not resolve targets for GEOIP");
        Require(!SiteProbe.DirectDomain("server.home.arpa") && !SiteProbe.DirectDomain("example.onion"), "Do not resolve private or special-use names directly");
        foreach (string ip in new[] { "127.0.0.1", "192.168.0.1", "100.64.0.1", "::1", "::ffff:10.0.0.1", "fd00::1" })
            Require(!SiteProbe.PublicAddress(IPAddress.Parse(ip)), $"Direct TCP must reject {ip}");
        Require(SiteProbe.PublicAddress(IPAddress.Parse("1.1.1.1")) &&
            SiteProbe.PublicAddress(IPAddress.Parse("2606:4700:4700::1111")), "Public IPv4 and IPv6");
        Require(Engine.SiteForwardsDomain("ss") && !Engine.SiteForwardsDomain("wireguard"),
            "Exclude transports that may resolve the destination locally");
    }

    private static void CheckObservedRoute()
    {
        object Row(int source, int inbound, string host, string line) => new
        {
            id = Guid.NewGuid().ToString(),
            metadata = new { host, sourceIP = "127.0.0.1", network = "tcp", sourcePort = source.ToString(),
                inboundPort = inbound.ToString(), destinationPort = "443" },
            chains = new[] { line, "SITE-MAIN" }
        };
        var names = new Dictionary<string, string> { ["L1"] = "First", ["L2"] = "Actual" };
        SiteRoute Find(params object[] rows) =>
            Shell.SiteMonitorMatch(JsonSerializer.SerializeToElement(new { connections = rows }), Host, 50000, 18000, names);
        var actual = Row(50000, 18000, Host, "L2");
        Require(Find(Row(50001, 18000, Host, "L1"), Row(50000, 18001, Host, "L1"),
            Row(50000, 18000, "example.org", "L1"), actual) is { Id: "L2", Name: "Actual", Chain: "Actual / SITE-MAIN" },
            "Attribute only the matching connection");
        Require(Find(actual, actual) == null && Find() == null
            && Find(Row(50000, 18000, Host, "REJECT")) == null, "No attribution without unique node evidence");
    }

    private static void CheckRecommendation()
    {
        SiteSample Sample(string requested, string actual, int status, int ms) =>
            new(requested, requested, new(Host, SiteProbe.Status(status), ms, status,
                Route: actual == null ? null : new(actual, actual, actual)));
        var fast = Sample("Fast", "Fast", 302, 12);
        var good = Sample("Good", "Good", 200, 100);
        var unknown = Sample("Unknown", null, 200, 1);
        var wrong = Sample("Wrong", "Good", 200, 1);
        Require(SiteProbe.Recommend([fast, fast, good, good, unknown, unknown, wrong, wrong]) == "Good",
            "Prefer confirmed 2xx over redirects; ignore unconfirmed or mismatched lines");
        Require(SiteProbe.Recommend([good, Sample("Good", "Good", 403, 15), fast]) == null,
            "Insufficient evidence or a restricted response cannot recommend a line");
        var faster = Sample("Faster", "Faster", 200, 50);
        Require(SiteProbe.Recommend([good, good, faster, faster]) == "Faster", "Compare measured website timings");
    }

    private static async Task CheckConnect()
    {
        const string auth = "c2l0ZTpmaXh0dXJl";
        using var tunnel = new TunnelStub("HTTP/1.1 200 Connection established\r\n\r\n");
        await SiteProbe.ConnectTunnel(tunnel, Host, auth, CancellationToken.None);
        Require(tunnel.Request == $"CONNECT {Host}:443 HTTP/1.1\r\nHost: {Host}:443\r\nProxy-Authorization: Basic {auth}\r\n\r\n",
            "Proxy receives the name and no locally resolved target IP");
        using var denied = new TunnelStub("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n");
        try
        {
            await SiteProbe.ConnectTunnel(denied, Host, auth, CancellationToken.None);
            throw new InvalidOperationException("A denied proxy tunnel must never fall back to direct");
        }
        catch (IOException) { }
    }

    private sealed class TunnelStub(string response) : MemoryStream(Encoding.ASCII.GetBytes(response), writable: false)
    {
        internal string Request { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Request = Encoding.ASCII.GetString(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }

    private static async Task CheckProxyStages()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var probe = SiteProbe.Measure("probe.invalid", new SiteProxy(port, "c2l0ZTpmaXh0dXJl"),
            3, stop.Token);
        using (var peer = await listener.AcceptTcpClientAsync(stop.Token))
        {
            using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            Require(await reader.ReadLineAsync().WaitAsync(stop.Token) == "CONNECT probe.invalid:443 HTTP/1.1",
                "Proxy mode must send the unresolved domain to loopback");
            string line;
            do { line = await reader.ReadLineAsync().WaitAsync(stop.Token); }
            while (!string.IsNullOrEmpty(line));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"),
                stop.Token);
            var result = await probe;
            Require(result is { State: "连接失败", Code: 0, Route: null,
                Stages: { DnsMs: null, TcpMs: >= 0, ConnectMs: null, TlsMs: null, HttpMs: null, Failed: "CONNECT" } },
                "Record only observed phases and stop at a rejected tunnel");
        }
    }

    private static async Task Expect(int code, string state, Func<Task<HttpResponseMessage>> respond)
    {
        using var handler = new StubHandler(respond);
        using var client = new HttpClient(handler, disposeHandler: false);
        var result = await SiteProbe.Read(client, Host, CancellationToken.None);

        if (handler.RequestCount != 1 || !handler.SawExpectedRequest)
        {
            throw new InvalidOperationException(
                $"用例 {code}（{state}）：应只发送一次 GET {RootUrl}，且不含 Cookie 或 Authorization。");
        }

        if (result.Host != Host || result.State != state || result.Code != code)
        {
            throw new InvalidOperationException(
                $"预期 Host={Host}, State={state}, Code={code}；" +
                $"实际 Host={result.Host}, State={result.State}, Code={result.Code}。");
        }
    }

    private sealed class StubHandler(Func<Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        internal int RequestCount { get; private set; }
        internal bool SawExpectedRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            SawExpectedRequest = request.Method == HttpMethod.Get
                && request.RequestUri?.AbsoluteUri == RootUrl
                && !request.Headers.Contains("Cookie")
                && !request.Headers.Contains("Authorization");

            return respond();
        }
    }
}
