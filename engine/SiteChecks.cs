using System;
using System.Net;
using System.Net.Http;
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
