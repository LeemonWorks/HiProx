using System.Net;
using System.Net.Http;

namespace HiProx.PhaseOne;

public sealed class ProbeFailedException(HttpStatusCode code) : HttpRequestException("线路探测未通过", null, code);

// Calls the authenticated loopback core API. The injected client already owns the
// loopback base address and auth headers; a failed probe throws instead of returning an old sample.
public sealed class CoreDelayClient(HttpClient client, int timeoutMs = 3000)
{

    public async Task<int> MeasureAsync(string lineName, Uri target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(lineName);
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        var path = "/proxies/" + Uri.EscapeDataString(lineName) + "/delay"
            + "?url=" + Uri.EscapeDataString(target.AbsoluteUri)
            + "&timeout=" + timeoutMs + "&strict=1&expected=204";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        {
            try
            {
                using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (error.RootElement.ValueKind == JsonValueKind.Object && error.RootElement.TryGetProperty("message", out var message) &&
                    message.ValueKind == JsonValueKind.String && (response.StatusCode, message.GetString()) is
                    (HttpStatusCode.ServiceUnavailable, "An error occurred in the delay test") or
                    (HttpStatusCode.GatewayTimeout, "Timeout"))
                    throw new ProbeFailedException(response.StatusCode);
            }
            catch (JsonException error) { throw new HttpRequestException("内核探测接口返回无效内容", error, response.StatusCode); }
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("core delay probe failed: HTTP " + (int)response.StatusCode, null, response.StatusCode);

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("delay", out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int delay) || delay <= 0)
            throw new InvalidDataException("core delay probe returned no usable delay value");
        return delay;
    }
}
