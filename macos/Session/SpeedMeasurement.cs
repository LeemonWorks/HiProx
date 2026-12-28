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

/// <summary>
/// One line's measurement reading. Positions 1-8 keep the phase one shape; the
/// remaining members carry the 5.1.2 stage details the queue and UI display.
/// </summary>
public sealed record SpeedMeasurementResult(
    double? DelayMs,
    int Attempts,
    int Passed,
    double? FirstMs,
    double? Speed,
    bool LowConfidence,
    int Bytes,
    string? Error)
{
    public int BodyMs { get; init; }
    public int DownloadFirst { get; init; }
    public int LongestGap { get; init; }
    public int AlternateMs { get; init; }
    public string Source { get; init; } = "";
    public string Note { get; init; } = "";
    public bool DelayFailed { get; init; }
    public bool DownloadFailed { get; init; }
}

/// <summary>The three-sample delay stage of one line, shaped like 5.1.2's standard probe.</summary>
public sealed record DelaySample(int Attempts, IReadOnlyList<int> Samples, string? Error, string? Note)
{
    public int Passed => Samples.Count;
    public double? MedianMs => SpeedMeasurement.Median(Samples);
    public bool DelayFailed => Attempts > 0 && Samples.Count == 0;
}

/// <summary>Mutable per-attempt download counters, equivalent to 5.1.2's BenchReading transfer fields.</summary>
public sealed class DownloadReading
{
    public int Limit { get; internal set; }
    public int Bytes { get; internal set; }
    public int TimedBytes { get; internal set; }
    public int FirstBytes { get; internal set; }
    public int DownloadFirst { get; internal set; }
    public int BodyMs { get; internal set; }
    public int LongestGap { get; internal set; }
    public int PreviousBytes { get; set; }
    public bool LowConfidence { get; internal set; }
    public bool Retry { get; internal set; }
    public string Source { get; internal set; } = "";
    public string Note { get; internal set; } = "";
    public int TotalBytes => PreviousBytes + Bytes;

    public bool StableSample => !LowConfidence && TimedBytes >= 256 * 1024 && BodyMs >= 250 &&
        LongestGap <= Math.Max(100, BodyMs / 4);

    public void Start(int limit)
    {
        Limit = limit;
        Bytes = TimedBytes = FirstBytes = DownloadFirst = BodyMs = LongestGap = PreviousBytes = 0;
        Source = Note = "";
        Retry = false;
        LowConfidence = limit < SpeedMeasurement.MinimumSampleBytes;
    }
}

/// <summary>
/// Per-node speed measurement for the macOS phase one session, ported from the
/// HiProx 5.1.2 SpeedQueue.cs / Benchmark.cs stages:
///
/// * delay       three attempts; Quick and Smart screen with the 5.1.2 rules,
///               Deep and Baseline always run all three, and a steady line may
///               use a shorter timeout.
/// * first       one Head request through the shared Core benchmark group.
/// * download    adaptive source selection (Cloudflare, OVHcloud, Singapore),
///               HTTP 429 cooling, warm-up trimming, stall and stability checks,
///               same-source repeats and low confidence instead of a fake value.
///
/// Every routed call is supplied by the caller, so this type never binds a Core
/// group itself and never fabricates a sample.
/// </summary>
public static class SpeedMeasurement
{
    public const int MiB = 1024 * 1024;
    public const int MinimumSampleBytes = MiB;
    public const int MaxDownloadSelection = 1024;
    public const int AutomaticSources = 3;
    public const int DelayAttempts = 3;
    public const int TransferChunkBytes = 64 * 1024;

    public static readonly string[] SourceNames = ["Cloudflare", "OVHcloud", "OVHcloud 新加坡", "Hetzner", "自定义"];
    public static readonly TimeSpan DelayFreshness = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan SpeedFreshness = TimeSpan.FromHours(6);

    const int MinimumTimedBytes = 128 * 1024;
    const int FirstByteTimeoutMs = 12_000;
    const int StallTimeoutMs = 5_000;
    const int HeaderTimeoutMs = 5_500;

    /// <summary>Adaptive delay concurrency: 5.1.2 ProbeBudget.</summary>
    public sealed class ProbeBudget(int start = 2)
    {
        private readonly int initial = Math.Max(1, start);
        private int size = Math.Max(1, start), samples, slow;

        public int Limit(int max) => Math.Min(size, Math.Max(1, max));

        public void Reset()
        {
            size = initial;
            samples = slow = 0;
        }

        public void Observe(bool healthy, int max)
        {
            if (!healthy) slow++;
            var limit = Limit(max);
            if (++samples < Math.Max(4, limit)) return;
            if (slow * 3 >= samples) size = Math.Max(1, limit / 2);
            else if (slow == 0) size = Math.Min(Math.Max(1, max), limit + 1);
            samples = slow = 0;
        }
    }

    /// <summary>Per-source HTTP 429 cooling, 5.1.2 OriginLimits.</summary>
    public sealed class OriginLimits
    {
        private readonly long[] until = new long[SourceNames.Length];
        private readonly int[] backoff = [.. Enumerable.Repeat(30, SourceNames.Length)];

        public void Clear()
        {
            Array.Clear(until);
            Array.Fill(backoff, 30);
        }

        public bool Active => until.Any(value => value > Environment.TickCount64);

        public bool Cooling(int origin) => origin >= 0 && origin < until.Length &&
            Environment.TickCount64 < until[origin];

        public void Success(int origin)
        {
            if (origin >= 0 && origin < backoff.Length) backoff[origin] = 30;
        }

        public void Pause(int origin, RetryConditionHeaderValue? retry)
        {
            if (origin < 0 || origin >= until.Length) return;
            var wait = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(backoff[origin]);
            backoff[origin] = Math.Min(120, backoff[origin] * 2);
            until[origin] = Environment.TickCount64 +
                (long)Math.Clamp(wait.TotalMilliseconds, 1_000, TimeSpan.FromDays(1).TotalMilliseconds);
        }
    }

    /// <summary>Download source selection and reuse rules for one attempt series.</summary>
    public sealed record DownloadOptions(
        string Choice = "自动",
        string Custom = "",
        int Preferred = 0,
        bool Adaptive = false,
        bool Defer = false,
        bool Retry = false);

    public static bool SupportsTcp(string type) => type is "ss" or "ssr" or "vmess" or "vless" or "trojan" or
        "http" or "socks5" or "snell" or "anytls";

    /// <summary>5.1.2 DelayTimeout: a steady line does not need the full timeout.</summary>
    public static int DelayTimeout(string type, int recentMs, int max)
    {
        var ceiling = Math.Clamp(max, 2, 8);
        if (recentMs <= 0) return ceiling;
        var floor = type == "vless" ? 6 : type is "hysteria2" or "tuic" ? 5 : type == "anytls" ? 4 : 3;
        return Math.Min(ceiling, Math.Max(floor, (int)Math.Ceiling(1 + recentMs * 0.005)));
    }

    public static double? Median(IReadOnlyList<int> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.OrderBy(value => value).ToArray();
        return (sorted[(sorted.Length - 1) / 2] + (double)sorted[sorted.Length / 2]) / 2;
    }

    public static bool ConsistentDelays(IReadOnlyList<int> samples) => samples.Count == 2 &&
        Math.Abs(samples[0] - samples[1]) <= Math.Max(20, Math.Min(samples[0], samples[1]) / 5);

    public static string Label(string source, string custom) => source == "自定义" ? custom : source;

    /// <summary>
    /// Runs the delay stage. <paramref name="screen"/> is the 5.1.2 queue screening:
    /// a miss stops Smart (and any VLESS) at once, two agreeing samples stop the rest.
    /// </summary>
    public static async Task<DelaySample> DelayAsync(SpeedTestMode mode, bool screen, string type, int recentMs,
        int maxSeconds, Func<CancellationToken, Task<int>> probe, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(probe);
        string? note = null;
        var samples = new List<int>(DelayAttempts);
        var attempts = 0;
        for (var index = 0; index < DelayAttempts; index++)
        {
            token.ThrowIfCancellationRequested();
            var seconds = recentMs > 0 && samples.Count == index
                ? DelayTimeout(type, recentMs, maxSeconds)
                : Math.Clamp(maxSeconds, 2, 8);
            var result = await ProbeAsync(probe, seconds, token).ConfigureAwait(false);
            attempts++;
            if (result.Ok) samples.Add(result.Milliseconds);
            else note = result.Error;
            if (!screen) continue;
            if (index == 0 && !result.Ok && (mode == SpeedTestMode.Smart || type == "vless")) break;
            if (index == 1 && (samples.Count == 0 || ConsistentDelays(samples))) break;
        }
        var error = samples.Count > 0 && samples.Count < attempts
            ? $"统一延迟仅成功 {samples.Count}/{attempts} 次"
            : null;
        return new DelaySample(attempts, samples, error, error is null ? null : note);
    }

    /// <summary>
    /// Downloads from the selected or automatic source, repeating the same source
    /// for comparability. Returns the accepted speed; throws InvalidDataException
    /// with the notes in <see cref="DownloadReading.Note"/> when nothing was confirmed.
    /// </summary>
    public static async Task<double> SampleAsync(HttpClient client, DownloadReading reading, int limit,
        DownloadOptions options, OriginLimits limits, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(limits);
        token.ThrowIfCancellationRequested();
        reading.Start(limit);
        var chosen = Array.IndexOf(SourceNames, options.Choice);
        if (chosen < 0 && options.Choice != "自动") throw new InvalidDataException("未知下载测速源");
        var order = chosen >= 0
            ? [chosen]
            : Enumerable.Range(0, AutomaticSources)
                .Select(index => (Math.Max(0, options.Preferred) + index) % AutomaticSources).ToArray();
        var available = order.Where(origin => !limits.Cooling(origin)).ToArray();
        if (available.Length == 0)
        {
            reading.Note = chosen < 0 ? "可选测速源均在限流，请稍后重试" : options.Choice + " 限流中，请稍后重试";
            throw new InvalidDataException(reading.Note);
        }

        var errors = new List<string>();
        var clock = Stopwatch.StartNew();
        var spent = 0;
        double? first = null;
        var primary = -1;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var remaining = 22_000 - (int)clock.ElapsedMilliseconds;
            var allowance = limit - spent;
            if (remaining < 1_000 || allowance <= 0) break;
            var repeat = first.HasValue;
            var cross = repeat && attempt == 2 && available.Length > 1 && primary == available[0] &&
                limit >= 3 * MiB && allowance >= MiB;
            var origin = cross ? available[1] : repeat ? primary : available[attempt % available.Length];
            if (limits.Cooling(origin)) break;
            if (!repeat && attempt >= available.Length && available.Length > 1) break;
            if (!repeat && available.Length == 1 && attempt > 1) break;
            var reserve = limit >= 3 * MiB && available.Length > 1 && attempt < 2 && (attempt == 0 || repeat) ? MiB : 0;
            var size = !repeat && allowance >= 2 * MiB ? (allowance - reserve) / 2 : allowance - reserve;
            if (size <= 0) break;
            var sample = repeat ? new DownloadReading() : reading;
            sample.Start(size);
            sample.PreviousBytes = spent;
            sample.Source = SourceNames[origin];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(Math.Min(remaining, repeat ? 6_000 : attempt == 0 ? 12_500 : attempt == 1 ? 6_000 : 4_000));
            try
            {
                var speed = await DownloadAsync(client, SourceUrl(origin, size, options.Custom), sample, size,
                    range: origin != 0, limits, origin, options.Defer && !repeat, deadline.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                limits.Success(origin);
                if (sample.Note.Length > 0) errors.Add(sample.Note);
                if (cross)
                {
                    errors.Add($"{sample.Source} 对照 {speed:F2} MB/s" + (sample.LowConfidence ? "（参考）" : ""));
                    if (!sample.LowConfidence && Math.Max(speed, first!.Value) > 3 * Math.Min(speed, first.Value))
                    {
                        reading.LowConfidence = true;
                        errors.Add("跨站差异较大，仅供参考");
                    }
                    break;
                }
                if (repeat)
                {
                    if (sample.LowConfidence) errors.Add("同源复测样本不足");
                    else if (reading.LowConfidence)
                    {
                        reading.LowConfidence = false;
                        first = speed;
                        errors.Add("采用同源复测值");
                    }
                    else
                    {
                        var ratio = Math.Max(speed, first!.Value) / Math.Min(speed, first.Value);
                        errors.Add($"同源复测 {speed:F2} MB/s");
                        if (ratio > 2)
                        {
                            reading.LowConfidence = true;
                            errors.Add("两次差异过大，仅供参考");
                        }
                        else
                        {
                            // Weight by sustained transfer time; the reads need not be equal in size.
                            first = (reading.TimedBytes + sample.TimedBytes) /
                                (reading.TimedBytes / first.Value + sample.TimedBytes / speed);
                        }
                    }
                    if (reserve > 0 && clock.ElapsedMilliseconds < 17_000) continue;
                    break;
                }
                first = speed;
                primary = origin;
                if (origin != order[0] && errors.Count == 0) errors.Add("当前线路测速源限流，已换源");
                if (attempt > 0) errors.Add("换源或重试成功");
                if (options.Adaptive && reading.StableSample)
                {
                    errors.Add("首轮平稳");
                    break;
                }
                if (allowance < 2 * MiB || attempt >= 2 || clock.ElapsedMilliseconds >= 14_000) break;
            }
            catch (Exception failure) when (failure is OperationCanceledException or IOException or
                HttpRequestException or InvalidDataException)
            {
                token.ThrowIfCancellationRequested();
                errors.Add((cross ? "对照未完成 · " : repeat ? "同源复测未完成 · " : "") + sample.Source + " " +
                    Reason(failure, sample.Bytes));
                if (repeat || available.Length == 1 && failure is InvalidDataException) break;
                if (options.Defer)
                {
                    reading.Retry = allowance - sample.Bytes >= 128 * 1024;
                    break;
                }
                if (options.Retry && (available.Length == 1 || attempt >= 1)) break;
            }
            finally
            {
                spent += sample.Bytes;
                if (!ReferenceEquals(sample, reading)) reading.PreviousBytes += sample.Bytes;
            }
        }

        reading.Note = string.Join("；", errors);
        if (first.HasValue) return first.Value;
        throw new InvalidDataException("下载未确认 · " + reading.Note);
    }

    public static Uri SourceUrl(int origin, int bytes, string custom) => origin switch
    {
        0 => new Uri(FormattableString.Invariant($"https://speed.cloudflare.com/__down?bytes={bytes}"), UriKind.Absolute),
        1 => new Uri("https://lil1-rbx.speedtest.network.ovh.net/files/100Mb.dat", UriKind.Absolute),
        2 => new Uri("https://sin1-sgp.speedtest.network.ovh.net/files/100Mb.dat", UriKind.Absolute),
        3 => new Uri("https://fsn1-speed.hetzner.com/100MB.bin", UriKind.Absolute),
        _ => new Uri(custom, UriKind.Absolute)
    };

    static async Task<(bool Ok, int Milliseconds, string? Error)> ProbeAsync(
        Func<CancellationToken, Task<int>> probe, int seconds, CancellationToken token)
    {
        using var stage = CancellationTokenSource.CreateLinkedTokenSource(token);
        stage.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 8)));
        try
        {
            var value = await probe(stage.Token).WaitAsync(stage.Token).ConfigureAwait(false);
            return value <= 0 ? (false, 0, "延迟测速返回无效值") : (true, value, null);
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

    static async Task<double> DownloadAsync(HttpClient client, Uri url, DownloadReading reading, int limit,
        bool range, OriginLimits limits, int origin, bool deferHeaders, CancellationToken token)
    {
        if (limit <= 0) throw new InvalidDataException("下载预算不足");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (range) request.Headers.Range = new RangeHeaderValue(0, limit - 1);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        request.Headers.AcceptEncoding.ParseAdd("identity");
        var elapsed = Stopwatch.StartNew();
        using var headers = deferHeaders ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        if (headers is not null) headers.CancelAfter(HeaderTimeoutMs);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            headers?.Token ?? token).ConfigureAwait(false);
        headers?.CancelAfter(Timeout.Infinite);
        var status = (int)response.StatusCode;
        if (status == 429)
        {
            limits.Pause(origin, response.Headers.RetryAfter);
            throw new InvalidDataException("测速源限流 HTTP 429");
        }
        if (status >= 500) throw new HttpRequestException("测速源返回 HTTP " + status, null, response.StatusCode);
        if (response.StatusCode != (range ? HttpStatusCode.PartialContent : HttpStatusCode.OK))
            throw new InvalidDataException("测速源返回 HTTP " + status);
        var contentRange = response.Content.Headers.ContentRange;
        if (range && (contentRange?.From != 0 || contentRange.To != limit - 1 || contentRange.Unit != "bytes"))
            throw new InvalidDataException("测速文件响应异常，未更新速度");
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("测速文件响应异常，未更新速度");
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("测速文件响应异常，未更新速度");
        if (response.Content.Headers.ContentLength is long size && size != limit)
            throw new InvalidDataException("测速文件响应异常，未更新速度");
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await ReadBodyAsync(stream, reading, limit, elapsed, token).ConfigureAwait(false);
    }

    /// <summary>5.1.2 ReadDownload: warm-up trim, stall gaps, stability split and a bounded sample.</summary>
    static async Task<double> ReadBodyAsync(Stream stream, DownloadReading reading, int limit, Stopwatch request,
        CancellationToken token)
    {
        var buffer = new byte[Math.Min(TransferChunkBytes, limit)];
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var clock = new Stopwatch();
        var bodyStart = Stopwatch.StartNew();
        int warmBytes = 0, lastBlock = 0, steadyStart = 0, splitBytes = 0, weakBytes = 0;
        TimeSpan warmTime = default, steadyTime = default, splitTime = default, weakSplit = default;
        // Fit arrival times across blocks so short fast transfers are not just timer rounding.
        int points = 0;
        double sumX = 0, sumY = 0, sumXX = 0, sumXY = 0;
        while (true)
        {
            var block = Math.Min(buffer.Length, limit - reading.Bytes);
            if (reading.Bytes < TransferChunkBytes) block = Math.Min(block, TransferChunkBytes - reading.Bytes);
            if (block <= 0) throw new InvalidDataException("测速文件响应异常，未更新速度");
            idle.CancelAfter(reading.Bytes == 0 ? FirstByteTimeoutMs : StallTimeoutMs);
            int read;
            try { read = await stream.ReadAsync(buffer.AsMemory(0, block), idle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && idle.IsCancellationRequested)
            {
                throw new InvalidDataException(reading.Bytes == 0 ? "等待首个数据块超时" : "正文传输停顿超过 5 秒");
            }
            if (read == 0)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("下载提前结束，未更新速度");
            }
            if (reading.Bytes == 0)
            {
                reading.DownloadFirst = (int)request.ElapsedMilliseconds;
                reading.FirstBytes = read;
                clock.Start();
            }
            var elapsed = clock.Elapsed;
            var ms = (int)elapsed.TotalMilliseconds;
            reading.LongestGap = Math.Max(reading.LongestGap, ms - reading.BodyMs);
            reading.BodyMs = ms;
            reading.Bytes += read;
            token.ThrowIfCancellationRequested();

            // Drop a short startup burst, but keep every stall inside the sustained window.
            if (warmBytes == 0 && reading.Bytes == TransferChunkBytes && ms <= 1_500 && reading.Bytes < limit / 2)
            {
                warmBytes = reading.Bytes;
                warmTime = elapsed;
            }
            if (warmBytes > 0 && reading.Bytes - lastBlock >= 16 * 1024 && ms <= 500)
            {
                double x = reading.Bytes - warmBytes, y = (elapsed - warmTime).TotalSeconds;
                points++;
                sumX += x;
                sumY += y;
                sumXX += x * x;
                sumXY += x * y;
                lastBlock = reading.Bytes;
            }
            // Judge stability after the ramp without dropping the ramp from the speed.
            if (weakBytes == 0 && reading.Bytes >= 160 * 1024)
            {
                weakSplit = elapsed;
                weakBytes = reading.Bytes;
            }
            if (steadyStart == 0 && reading.Bytes >= 256 * 1024)
            {
                steadyTime = elapsed;
                steadyStart = reading.Bytes;
            }
            if (splitBytes == 0 && reading.Bytes >= 512 * 1024)
            {
                splitTime = elapsed;
                splitBytes = reading.Bytes;
            }

            if (!SampleReady(reading.Bytes, ms, limit)) continue;
            var timedBytes = reading.Bytes - Math.Max(reading.FirstBytes, warmBytes);
            if (limit >= MinimumSampleBytes && reading.Bytes < limit && ms is >= 4_000 and < 6_000 &&
                reading.Bytes < 512 * 1024 && reading.DownloadFirst + ms < 10_000) continue;
            if (limit >= MinimumSampleBytes && reading.Bytes < limit && ms >= 6_000 &&
                CanCompleteWeakSample(timedBytes, ms, reading.DownloadFirst + ms)) continue;

            reading.TimedBytes = timedBytes;
            var duration = elapsed - warmTime;
            reading.LowConfidence = limit < MinimumSampleBytes || timedBytes < MinimumTimedBytes ||
                duration.TotalMilliseconds < 100;
            if (!reading.LowConfidence && ms >= 600)
            {
                var firstMs = (splitTime - steadyTime).TotalMilliseconds;
                var restMs = (elapsed - splitTime).TotalMilliseconds;
                var firstCount = splitBytes - steadyStart;
                var restCount = reading.Bytes - splitBytes;
                if (restCount < 128 * 1024 && weakBytes > 0)
                {
                    firstCount = weakBytes - Math.Max(warmBytes, reading.FirstBytes);
                    restCount = reading.Bytes - weakBytes;
                    firstMs = (weakSplit - warmTime).TotalMilliseconds;
                    restMs = (elapsed - weakSplit).TotalMilliseconds;
                }
                if (UnsteadyTransfer(firstCount, firstMs, restCount, restMs, reading.LongestGap, ms))
                {
                    reading.LowConfidence = true;
                    reading.Note = "传输波动较大，仅供参考";
                }
            }
            if (!reading.LowConfidence && ms <= 500 && points >= 16 && reading.LongestGap <= 25)
            {
                var divisor = points * sumXX - sumX * sumX;
                var slope = divisor == 0 ? 0 : (points * sumXY - sumX * sumY) / divisor;
                if (slope > 0 && Math.Abs(slope * timedBytes / duration.TotalSeconds - 1) < 0.08)
                    return 1e-6 / slope;
            }
            return timedBytes > 0 && duration.TotalMilliseconds >= 1
                ? timedBytes / 1_000_000d / duration.TotalSeconds
                : reading.Bytes / 1_000_000d / Math.Max(.001, request.Elapsed.TotalSeconds);
        }
    }

    static bool SampleReady(int bytes, int ms, int limit) => bytes >= limit ||
        ms >= 1_500 && bytes >= MiB || ms >= 4_000 && bytes >= 256 * 1024 ||
        ms >= 6_000 && bytes >= 32 * 1024 || ms >= 12_000 && bytes >= 8 * 1024;

    static bool CanCompleteWeakSample(int timedBytes, int elapsedMs, int requestMs) =>
        timedBytes is >= 96 * 1024 and < 128 * 1024 && elapsedMs < 8_500 &&
        requestMs + elapsedMs * (128 * 1024d / timedBytes - 1) < 11_000;

    static bool UnsteadyTransfer(int first, double firstMs, int rest, double restMs, int gap, int ms)
    {
        if (gap >= 1_000 && gap > ms / 2) return true;
        if (first < 80 * 1024 || rest < 80 * 1024 || firstMs < 1 || restMs < 1) return false;
        var ratio = (first / firstMs) / (rest / restMs);
        return ratio > 3 || ratio < 1d / 3;
    }

    static string Reason(Exception failure, int bytes) => failure switch
    {
        InvalidDataException => failure.Message,
        HttpRequestException { StatusCode: not null } http => http.Message,
        OperationCanceledException => "请求超时",
        HttpRequestException http when http.InnerException is System.Security.Authentication.AuthenticationException =>
            "TLS 握手失败",
        _ => bytes == 0 ? "未收到正文，连接失败" : "正文传输中断"
    };

    const int StabilizedBytes = 256 * 1024;
    const int DelaySamples = 3;
    const int DelaySampleTimeoutMs = 9_000;
    const int FirstResponseTimeoutMs = 10_000;
    const int DownloadTimeoutMs = 30_000;
    const int StalledTimeoutMs = 5_000;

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

    static string? Append(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "；" + next;

    static string DetailSuffix(string? detail) =>
        string.IsNullOrWhiteSpace(detail) ? "" : "：" + detail;

    static string Describe(Exception failure)
    {
        var text = failure switch
        {
            HttpRequestException { StatusCode: not null } http => "HTTP " + (int)http.StatusCode.Value,
            _ when !string.IsNullOrWhiteSpace(failure.Message) => failure.Message,
            _ => failure.GetType().Name
        };
        text = text.Trim();
        return text.Length <= 240 ? text : text[..240];
    }

    static bool IsMeasurementFailure(Exception failure) =>
        failure is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException
            or TimeoutException or System.Net.Sockets.SocketException or FormatException
            or OverflowException or ObjectDisposedException or NotSupportedException;
}
