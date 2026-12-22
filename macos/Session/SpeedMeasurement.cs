using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HiProx.PhaseOne;

public enum SpeedTestMode
{
    Quick,
    Smart,
    Deep,
    Baseline
}

public sealed record SpeedMeasurementResult(
    double? DelayMs,
    int Attempts,
    int Passed,
    double? FirstMs,
    double? Speed,
    bool LowConfidence,
    int Bytes,
    string? Error);

/// <summary>
/// Per-node speed measurement for the macOS phase one session.
///
/// Quick keeps the historical one-sample delay probe. Smart adds a download only
/// after the delay probe responds. Deep and Baseline run the same three-sample
/// delay, first-response and download stages; the caller supplies a fixed target
/// for Baseline so repeated runs stay comparable.
///
/// All routed traffic goes through the client returned by <c>openRouted</c>. This
/// type never creates an HttpClient, edits a system proxy, or reads a stale
/// sample. The returned client is disposed here.
/// </summary>
public static class SpeedMeasurement
{
    const int MiB = 1024 * 1024;

    // Adopted from the 5.1.2 BenchReading / SpeedBudget thresholds.
    const int MinimumSampleBytes = MiB;
    const int MinimumTimedBytes = 128 * 1024;
    const int StabilizedBytes = 256 * 1024;
    const int DelaySamples = 3;
    const int DelaySampleTimeoutMs = 9_000;
    const int FirstResponseTimeoutMs = 10_000;
    const int DownloadTimeoutMs = 30_000;
    const int FirstByteTimeoutMs = 12_000;
    const int StalledTimeoutMs = 5_000;
    const int TransferChunkBytes = 64 * 1024;

    public static async Task<SpeedMeasurementResult> RunAsync(
        SpeedTestMode mode,
        Func<CancellationToken, Task<int>> delay,
        Func<CancellationToken, Task<HttpClient>> openRouted,
        Uri firstTarget,
        Uri downloadTarget,
        int downloadBytes,
        CancellationToken token)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode), "未知测速模式。");
        ArgumentNullException.ThrowIfNull(delay);
        token.ThrowIfCancellationRequested();

        bool downloadStage = mode is SpeedTestMode.Smart or SpeedTestMode.Deep or SpeedTestMode.Baseline;
        bool firstStage = mode is SpeedTestMode.Deep or SpeedTestMode.Baseline;
        if (downloadStage)
        {
            ArgumentNullException.ThrowIfNull(openRouted);
            ArgumentNullException.ThrowIfNull(downloadTarget);
            if (downloadBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(downloadBytes), "下载字节上限必须大于 0。");
        }
        if (firstStage && firstTarget is null)
            throw new ArgumentNullException(nameof(firstTarget));

        var samples = new List<int>(DelaySamples);
        int attempts = 0;
        string? error = null;
        int limit = mode == SpeedTestMode.Quick ? 1 : DelaySamples;

        for (int index = 0; index < limit; index++)
        {
            token.ThrowIfCancellationRequested();
            attempts++;
            var probe = await ProbeDelayAsync(delay, token).ConfigureAwait(false);
            if (probe.Ok)
                samples.Add(probe.Milliseconds);
            else
                error = probe.Error;

            if (mode == SpeedTestMode.Quick)
                break;
            if (mode == SpeedTestMode.Smart)
            {
                // 5.1.2 screening: one miss stops Smart; two agreeing samples stop it.
                if (index == 0 && !probe.Ok)
                    break;
                if (index == 1 && (samples.Count == 0 || ConsistentDelays(samples)))
                    break;
            }
        }

        token.ThrowIfCancellationRequested();

        double? delayMs = samples.Count == 0 ? null : Median(samples);
        if (samples.Count == 0)
            error = $"延迟测速 {attempts} 次均失败" + DetailSuffix(error);
        else if (samples.Count < attempts)
            error = $"统一延迟仅成功 {samples.Count}/{attempts} 次" + DetailSuffix(error);

        if (mode == SpeedTestMode.Quick || (mode == SpeedTestMode.Smart && samples.Count == 0))
            return new SpeedMeasurementResult(delayMs, attempts, samples.Count, null, null, false, 0, error);

        HttpClient? client = null;
        double? firstMs = null;
        double? speed = null;
        bool lowConfidence = false;
        int bytes = 0;

        try
        {
            try
            {
                client = await OpenRoutedAsync(openRouted!, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                error = Append(error, "测速通道打开超时");
            }
            catch (Exception failure) when (IsMeasurementFailure(failure))
            {
                token.ThrowIfCancellationRequested();
                error = Append(error, "测速通道打开失败" + DetailSuffix(Describe(failure)));
            }

            if (client is not null)
            {
                if (firstStage)
                {
                    var first = await MeasureFirstAsync(client, firstTarget!, token).ConfigureAwait(false);
                    firstMs = first.Milliseconds;
                    if (first.Error is not null)
                        error = Append(error, "首次请求失败" + DetailSuffix(first.Error));
                }

                if (downloadStage)
                {
                    var download = await DownloadAsync(client, downloadTarget!, downloadBytes, token).ConfigureAwait(false);
                    speed = download.Speed;
                    lowConfidence = download.LowConfidence;
                    bytes = download.Bytes;
                    if (download.Error is not null)
                        error = Append(error, "下载测速失败" + DetailSuffix(download.Error));
                }
            }
        }
        finally
        {
            client?.Dispose();
        }

        token.ThrowIfCancellationRequested();
        return new SpeedMeasurementResult(delayMs, attempts, samples.Count, firstMs, speed, lowConfidence, bytes, error);
    }

    static async Task<(bool Ok, int Milliseconds, string? Error)> ProbeDelayAsync(
        Func<CancellationToken, Task<int>> delay,
        CancellationToken token)
    {
        using var stage = CancellationTokenSource.CreateLinkedTokenSource(token);
        stage.CancelAfter(DelaySampleTimeoutMs);
        try
        {
            int value = await delay(stage.Token).WaitAsync(stage.Token).ConfigureAwait(false);
            if (value <= 0)
                return (false, 0, "延迟测速返回无效值");
            return (true, value, null);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return (false, 0, "延迟测速超时");
        }
        catch (Exception failure) when (IsMeasurementFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            return (false, 0, Describe(failure));
        }
    }

    static async Task<HttpClient> OpenRoutedAsync(
        Func<CancellationToken, Task<HttpClient>> openRouted,
        CancellationToken token)
    {
        using var stage = CancellationTokenSource.CreateLinkedTokenSource(token);
        stage.CancelAfter(FirstResponseTimeoutMs);
        HttpClient? client = await openRouted(stage.Token).WaitAsync(stage.Token).ConfigureAwait(false);
        return client ?? throw new InvalidDataException("测速通道未返回客户端");
    }

    static async Task<(double? Milliseconds, string? Error)> MeasureFirstAsync(
        HttpClient client,
        Uri target,
        CancellationToken token)
    {
        using var stage = CancellationTokenSource.CreateLinkedTokenSource(token);
        stage.CancelAfter(FirstResponseTimeoutMs);
        using var request = new HttpRequestMessage(HttpMethod.Head, target);
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stage.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NoContent)
                throw new InvalidDataException($"HTTP {(int)response.StatusCode}，期望 204");
            return (Math.Max(1d, watch.Elapsed.TotalMilliseconds), null);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return (null, "首次请求超时");
        }
        catch (Exception failure) when (IsMeasurementFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            return (null, Describe(failure));
        }
    }

    static async Task<(double? Speed, bool LowConfidence, int Bytes, string? Error)> DownloadAsync(
        HttpClient client,
        Uri target,
        int limit,
        CancellationToken token)
    {
        using var stage = CancellationTokenSource.CreateLinkedTokenSource(token);
        stage.CancelAfter(DownloadTimeoutMs);
        var requestWatch = Stopwatch.StartNew();
        int bytes = 0;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Range = new RangeHeaderValue(0, limit - 1);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            request.Headers.AcceptEncoding.ParseAdd("identity");

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stage.Token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            long? expected = ValidateDownloadResponse(response, limit);
            using var stream = await response.Content.ReadAsStreamAsync(stage.Token).ConfigureAwait(false);

            var buffer = new byte[Math.Min(TransferChunkBytes, limit)];
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stage.Token);
            var bodyWatch = new Stopwatch();
            int firstChunk = 0, warmBytes = 0, warmMs = 0;
            int longestGap = 0, lastMs = 0;
            int steadyBytes = -1, steadyMs = 0, splitBytes = -1, splitMs = 0;
            bool capped = false;

            while (true)
            {
                int remaining = limit - bytes;
                if (remaining <= 0)
                {
                    capped = true;
                    break;
                }

                int size = Math.Min(buffer.Length, remaining);
                idle.CancelAfter(bytes == 0 ? FirstByteTimeoutMs : StalledTimeoutMs);
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer.AsMemory(0, size), idle.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (
                    !token.IsCancellationRequested && !stage.IsCancellationRequested && idle.IsCancellationRequested)
                {
                    throw new InvalidDataException(bytes == 0 ? "等待首个数据块超时" : "正文传输停顿超过 5 秒");
                }

                if (read == 0)
                    break;
                if (bytes == 0)
                {
                    firstChunk = read;
                    bodyWatch.Start();
                }

                bytes += read;
                int nowMs = (int)bodyWatch.ElapsedMilliseconds;
                longestGap = Math.Max(longestGap, nowMs - lastMs);
                lastMs = nowMs;

                // Drop a short startup burst, but keep all stalls in the sample.
                if (warmBytes == 0 && bytes >= TransferChunkBytes && nowMs <= 1500 && bytes < limit / 2)
                {
                    warmBytes = bytes;
                    warmMs = nowMs;
                }
                if (steadyBytes < 0 && bytes >= StabilizedBytes)
                {
                    steadyBytes = bytes;
                    steadyMs = nowMs;
                }
                if (splitBytes < 0 && bytes >= 512 * 1024)
                {
                    splitBytes = bytes;
                    splitMs = nowMs;
                }
            }

            token.ThrowIfCancellationRequested();
            if (bytes == 0)
                throw new InvalidDataException("下载未返回正文");
            if (!capped && expected is long declared && bytes != declared)
                throw new InvalidDataException($"下载长度异常，已接收 {bytes} 字节，声明 {declared} 字节");

            int bodyMs = (int)bodyWatch.ElapsedMilliseconds;
            int timedBytes = bytes - Math.Max(firstChunk, warmBytes);
            double timedSeconds = Math.Max(0, bodyMs - warmMs) / 1000d;
            bool low = limit < MinimumSampleBytes || timedBytes < MinimumTimedBytes || timedSeconds < 0.1;

            double? speed;
            // Decimal MB/s, matching HiProx 5.1.2.
            if (timedBytes > 0 && timedSeconds > 0)
            {
                speed = timedBytes / 1_000_000d / timedSeconds;
            }
            else
            {
                speed = bytes / 1_000_000d / Math.Max(0.001, requestWatch.Elapsed.TotalSeconds);
                low = true;
            }

            if (speed is not double value || value <= 0 || double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException("下载速度样本无效");

            if (!low && longestGap >= 1000 && longestGap > bodyMs / 2)
                low = true;
            if (!low && steadyBytes > 0 && splitBytes > 0 && bytes > splitBytes)
            {
                int firstCount = splitBytes - steadyBytes;
                int restCount = bytes - splitBytes;
                double firstSpan = splitMs - steadyMs;
                double restSpan = bodyMs - splitMs;
                if (firstCount >= 80 * 1024 && restCount >= 80 * 1024 && firstSpan > 0 && restSpan > 0)
                {
                    double ratio = (firstCount / firstSpan) / (restCount / restSpan);
                    if (ratio > 3 || ratio < 1d / 3)
                        low = true;
                }
            }

            return (speed, low, bytes, null);
        }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return (null, bytes > 0, bytes, "下载测速超时");
        }
        catch (Exception failure) when (IsMeasurementFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            return (null, bytes > 0, bytes, Describe(failure));
        }
    }

    static long? ValidateDownloadResponse(HttpResponseMessage response, int limit)
    {
        int status = (int)response.StatusCode;
        if (status == 429)
            throw new InvalidDataException("测速源限流 HTTP 429");
        if (status >= 500)
            throw new HttpRequestException("测速源返回 HTTP " + status, null, response.StatusCode);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
            throw new InvalidDataException("测速源返回 HTTP " + status);

        long? expected;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range is null ||
                !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                range.From != 0 ||
                range.To is not long to ||
                to < 0)
                throw new InvalidDataException("测速源范围响应异常");
            if (to >= limit)
                throw new InvalidDataException("测速源范围超出请求上限");
            if (range.Length is long total && (total <= 0 || to >= total))
                throw new InvalidDataException("测速源范围长度异常");

            expected = to + 1;
            if (response.Content.Headers.ContentLength is long declared && declared != expected)
                throw new InvalidDataException("测速源范围与长度不一致");
        }
        else
        {
            // Some test files ignore Range and answer 200. Accept the capped body.
            expected = response.Content.Headers.ContentLength;
        }

        if (response.Content.Headers.ContentEncoding.Any(
                encoding => !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("测速文件返回了压缩正文");
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("测速文件返回 HTML 页面");

        return expected;
    }

    static bool ConsistentDelays(List<int> samples) =>
        samples.Count == 2 &&
        Math.Abs(samples[0] - samples[1]) <= Math.Max(20, Math.Min(samples[0], samples[1]) / 5);

    static double Median(List<int> values)
    {
        var sorted = new List<int>(values);
        sorted.Sort();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + (double)sorted[middle]) / 2;
    }

    static string? Append(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "；" + next;

    static string DetailSuffix(string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? "" : "：" + detail;

    static string Describe(Exception failure)
    {
        string text = failure switch
        {
            HttpRequestException { StatusCode: not null } http => "HTTP " + (int)http.StatusCode.Value,
            HttpRequestException http when http.InnerException is not null =>
                http.Message + "（" + http.InnerException.GetType().Name + "）",
            _ => string.IsNullOrWhiteSpace(failure.Message) ? failure.GetType().Name : failure.Message
        };
        text = text.Trim();
        return text.Length <= 240 ? text : text[..240];
    }

    static bool IsMeasurementFailure(Exception failure) =>
        failure is HttpRequestException or IOException or InvalidDataException or JsonException
            or TimeoutException or System.Net.Sockets.SocketException or FormatException
            or OverflowException or ObjectDisposedException or NotSupportedException;
}
