using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private const int MiB = 1024 * 1024;
    private static readonly string[] SourcesForSpeed = ["自动", "Cloudflare", "OVHcloud", "OVHcloud 新加坡", "Hetzner", "自定义"];
    private sealed record Reading(DateTime At, SpeedMeasurementResult Result, string Source, int? Tcp = null);
    private sealed class Batch(string[] ids, SpeedTestMode mode, int budget, int per, string? single, bool automatic = false)
    {
        public readonly DateTime Started = DateTime.UtcNow;
        public readonly Dictionary<string, string> Stages = ids.ToDictionary(id => id, _ => "排队");
        public readonly Dictionary<string, Reading> Results = new();
        public readonly SpeedTestMode Mode = mode;
        public readonly int Budget = budget;
        public readonly int Per = per;
        public readonly string? Single = single;
        public readonly bool Automatic = automatic;
        public string? Active;
        public DateTime? Ended;
        public bool Cancelled, Interrupted;
        public int Bytes, DownloadDone;
    }

    private Batch? batch;
    private int speedBudget = 8;
    private int dailyBudget = 100;
    private bool autoSpeedCandidates;
    private DateTime autoBudgetDay;
    private long autoUsedBytes;
    private DateTime nextScheduledDownload;
    private string speedSource = "自动";
    private string customDownload = "";
    private double[] latencyColors = [80, 150, 250, 400];
    private double[] downloadColors = [.3, 1, 2, 5, 10];
    private readonly Dictionary<string, Reading> lastReadings = new();
    private readonly Dictionary<string, Reading> lastDownloads = new();
    private readonly Dictionary<string, List<Reading>> speedHistory = new();

    private void StartSpeed(JsonElement message, string op)
    {
        lock (sync)
        {
            if (core is null || speedStop is not null || siteStop is not null) return;
            var valid = lines.Select(line => line.Id).Where(id => !excluded.Contains(id)).ToHashSet(StringComparer.Ordinal);
            var single = op == "benchmark" ? String(message, "mode") : null;
            if (single is not null and not ("tcp" or "first" or "download" or "standard")) return;
            var ids = single is not null
                ? new[] { String(message, "id") ?? "" }
                : message.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Distinct().ToArray()
                    : valid.ToArray();
            if (ids.Length == 0 || ids.Any(id => !valid.Contains(id))) return;
            var kind = single == "download" ? SpeedTestMode.Smart
                : single is not null || op == "rescan" || Bool(message, "quick") ? SpeedTestMode.Quick
                : Bool(message, "smart") ? SpeedTestMode.Smart
                : Bool(message, "baseline") ? SpeedTestMode.Baseline : SpeedTestMode.Deep;
            var budget = kind == SpeedTestMode.Quick ? 0 : speedBudget;
            var per = Int(message, "perMiB");
            per = per is 1 or 2 or 5 ? per : 0;
            if (kind != SpeedTestMode.Quick)
            {
                if (ids.Length > 1024 || (ids.Length > budget && Int(message, "onceMiB") != ids.Length))
                {
                    Publish("下载预算不足或超过单组 1024 条，请调整所选线路。");
                    return;
                }
                budget = Math.Max(budget, ids.Length);
                if (per != 0) budget = Math.Min(budget, ids.Length * per);
            }
            batch = new Batch(ids, kind, budget * MiB, per, single);
            speedStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            running = RunSpeedAsync(core, batch, ids, speedStop);
        }
    }

    private void CancelSpeed()
    {
        lock (sync)
        {
            speedStop?.Cancel();
            Publish();
        }
    }

    private async Task RunSpeedAsync(CoreProcess current, Batch run, string[] ids, CancellationTokenSource stop)
    {
        var client = new CoreDelayClient(current.Control, probeTimeout * 1000);
        try
        {
            for (var index = 0; index < ids.Length; index++)
            {
                stop.Token.ThrowIfCancellationRequested();
                var id = ids[index];
                var limit = (run.Budget - run.Bytes) / (ids.Length - index);
                if (run.Per > 0) limit = Math.Min(limit, run.Per * MiB);
                var (url, name) = DownloadTarget(run.Mode, limit);
                lock (sync)
                {
                    run.Active = id;
                    run.Stages[id] = run.Single ?? (run.Mode == SpeedTestMode.Quick ? "测延迟" : "正在测速");
                    Publish();
                }
                var reading = await MeasureAsync(current, client, run, id, limit, url, name, stop.Token).ConfigureAwait(false);
                lock (sync)
                {
                    if (stop.IsCancellationRequested) break;
                    var sample = reading.Result;
                    run.Bytes += sample.Bytes;
                    if (sample.Bytes > 0) run.DownloadDone++;
                    run.Stages[id] = sample.Error is not null
                        ? sample.Passed > 0 || sample.FirstMs.HasValue ? "部分成功" : "失败"
                        : sample.LowConfidence ? "样本不足" : "完成";
                    run.Results[id] = reading;
                    if (run.Single is not ("tcp" or "first" or "download"))
                        delays[id] = sample.DelayMs is { } delay ? (int)Math.Round(delay) : null;
                    lastReadings[id] = reading;
                    if (sample.Bytes > 0 || run.Single == "download") lastDownloads[id] = reading;
                    if (sample.Attempts > 0 || sample.Speed.HasValue)
                    {
                        if (!speedHistory.TryGetValue(id, out var history)) speedHistory[id] = history = [];
                        history.Add(reading);
                        history.RemoveAll(row => row.At < DateTime.UtcNow.AddDays(-30));
                        if (history.Count > 60) history.RemoveAt(0);
                    }
                    Publish();
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException or InvalidOperationException)
        {
            run.Interrupted = true;
        }
        finally
        {
            lock (sync)
            {
                run.Cancelled = stop.IsCancellationRequested;
                foreach (var id in ids.Where(id => !run.Results.ContainsKey(id)))
                    run.Stages[id] = run.Cancelled ? "已取消" : "中断";
                run.Ended = DateTime.UtcNow;
                run.Active = null;
                if (run.Automatic) autoUsedBytes += run.Bytes;
                speedStop = null;
                stop.Dispose();
                SaveAndPublish();
            }
        }
    }

    private async Task<Reading> MeasureAsync(CoreProcess current, CoreDelayClient client, Batch run,
        string id, int limit, Uri url, string source, CancellationToken token)
    {
        int? tcp = null;
        SpeedMeasurementResult sample;
        if (run.Single is "tcp" or "first")
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            var time = Stopwatch.StartNew();
            try
            {
                if (run.Single == "tcp")
                {
                    var line = lines.First(value => value.Id == id);
                    using var socket = new TcpClient();
                    await socket.ConnectAsync((string)line.Config["server"],
                        Convert.ToInt32(line.Config["port"], CultureInfo.InvariantCulture), deadline.Token).ConfigureAwait(false);
                    tcp = Math.Max(1, (int)time.ElapsedMilliseconds);
                    sample = new(null, 0, 0, null, null, false, 0, null);
                }
                else
                {
                    using var routed = await current.OpenBenchmarkAsync(id, deadline.Token).ConfigureAwait(false);
                    time.Restart();
                    using var request = new HttpRequestMessage(HttpMethod.Head, target);
                    using var reply = await routed.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                    reply.EnsureSuccessStatusCode();
                    sample = new(null, 0, 0, Math.Max(1, time.Elapsed.TotalMilliseconds), null, false, 0, null);
                }
            }
            catch (Exception error) when (error is IOException or SocketException or HttpRequestException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                sample = new(null, 0, 0, null, null, false, 0, "探测未取得有效响应");
            }
        }
        else
        {
            Func<CancellationToken, Task<int>> delay = run.Single == "download"
                ? _ => Task.FromResult(1)
                : ct => client.MeasureAsync(id, target, ct);
            sample = await SpeedMeasurement.RunAsync(run.Mode, delay,
                ct => current.OpenBenchmarkAsync(id, ct), target, url, limit, token).ConfigureAwait(false);
            if (run.Single == "download") sample = sample with { DelayMs = null, Attempts = 0, Passed = 0 };
        }
        return new Reading(DateTime.UtcNow, sample, sample.Bytes > 0 ? source : "", tcp);
    }

    private (Uri Url, string Source) DownloadTarget(SpeedTestMode mode, int bytes)
    {
        if (downloadFixture is not null) return (downloadFixture, "本地测试");
        var source = speedSource == "自动" ? mode == SpeedTestMode.Baseline ? "OVHcloud" : "Cloudflare" : speedSource;
        var url = source switch
        {
            "Cloudflare" => $"https://speed.cloudflare.com/__down?bytes={bytes}",
            "OVHcloud" => "https://lil1-rbx.speedtest.network.ovh.net/files/100Mb.dat",
            "OVHcloud 新加坡" => "https://sin1-sgp.speedtest.network.ovh.net/files/100Mb.dat",
            "Hetzner" => "https://fsn1-speed.hetzner.com/100MB.bin",
            _ => customDownload
        };
        return (new Uri(url, UriKind.Absolute), source);
    }

    private void UpdateSpeedBudget(JsonElement message)
    {
        if (speedStop is not null) { Publish("请先结束当前测速再修改测速设置。"); return; }
        try
        {
            var mib = Int(message, "mib");
            var daily = Int(message, "autoBudgetMiB");
            var source = String(message, "source") ?? "自动";
            var download = (String(message, "downloadUrl") ?? "").Trim();
            if (mib is < 1 or > 32 || daily is < 1 or > 102400 || !SourcesForSpeed.Contains(source) ||
                source == "自定义" && !ValidDownload(download)) throw new InvalidDataException("测速设置无效");
            var latency = ReadColors(message, "latencyColors", latencyColors);
            var speed = ReadColors(message, "downloadColors", downloadColors);
            speedBudget = mib; dailyBudget = daily; speedSource = source; customDownload = download;
            autoSpeedCandidates = Bool(message, "autoCandidates");
            latencyColors = latency; downloadColors = speed;
            SaveAndPublish("测速设置已保存。");
        }
        catch (InvalidDataException error) { Publish(error.Message); }
    }

    private static bool ValidDownload(string url) => url.Length <= 2048 &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && !uri.IsLoopback;

    private static double[] ReadColors(JsonElement message, string key, double[] current)
    {
        if (!message.TryGetProperty(key, out var array)) return current;
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != current.Length) throw new InvalidDataException("颜色阈值无效");
        var values = array.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : -1).ToArray();
        if (values.Any(value => value <= 0 || !double.IsFinite(value)) || values.Zip(values.Skip(1)).Any(pair => pair.First >= pair.Second))
            throw new InvalidDataException("颜色阈值需严格递增");
        return values;
    }

    private JsonObject SpeedState() => new()
    {
        ["parallel"] = speedStop is null ? 0 : 1, ["budgetMiB"] = speedBudget, ["minMiB"] = 1, ["maxMiB"] = 32,
        ["autoBudgetMiB"] = dailyBudget, ["autoCandidates"] = autoSpeedCandidates,
        ["autoUsedBytes"] = autoBudgetDay == DateTime.UtcNow.Date ? autoUsedBytes : 0,
        ["maxSelection"] = int.MaxValue, ["maxDownloadSelection"] = 1024, ["source"] = speedSource,
        ["downloadUrl"] = customDownload, ["latencyColors"] = Numbers(latencyColors), ["downloadColors"] = Numbers(downloadColors),
        ["auto"] = new JsonObject(), ["queue"] = Queue()
    };

    private JsonNode? Queue()
    {
        if (batch is not { } run) return null;
        var stages = new JsonObject();
        foreach (var pair in run.Stages) stages[pair.Key] = pair.Value;
        return new JsonObject
        {
            ["quick"] = run.Mode == SpeedTestMode.Quick, ["smart"] = run.Mode == SpeedTestMode.Smart,
            ["baseline"] = run.Mode == SpeedTestMode.Baseline, ["running"] = speedStop is not null,
            ["cancelled"] = run.Cancelled, ["interrupted"] = run.Interrupted, ["cancelling"] = speedStop?.IsCancellationRequested ?? false,
            ["started"] = JsonValue.Create(run.Started), ["ended"] = JsonNodes.Value(run.Ended),
            ["total"] = run.Stages.Count, ["done"] = run.Results.Count, ["delayDone"] = run.Results.Count, ["active"] = run.Active,
            ["failed"] = run.Stages.Values.Count(stage => stage == "失败"), ["partial"] = run.Stages.Values.Count(stage => stage == "部分成功"),
            ["insufficient"] = run.Stages.Values.Count(stage => stage == "样本不足"), ["bytes"] = run.Bytes,
            ["downloadTotal"] = run.Mode == SpeedTestMode.Quick ? 0 : run.Stages.Count, ["downloadDone"] = run.DownloadDone,
            ["successfulDownloads"] = run.Results.Values.Count(row => row.Result.Speed.HasValue && !row.Result.LowConfidence),
            ["budget"] = run.Budget, ["per"] = run.Per, ["capacity"] = 1, ["limit"] = 1, ["stages"] = stages,
            ["automatic"] = run.Automatic
        };
    }

    private void SendResults()
    {
        lock (sync)
        {
            if (batch is not { Ended: not null } run) return;
            var rows = new JsonObject();
            foreach (var pair in run.Results)
            {
                var r = pair.Value;
                rows[pair.Key] = new JsonObject { ["ms"] = r.Result.DelayMs, ["speed"] = r.Result.Speed, ["low"] = r.Result.LowConfidence,
                    ["source"] = r.Source, ["error"] = r.Result.Error, ["at"] = JsonValue.Create(r.At) };
            }
            Send(new JsonObject { ["kind"] = "speedResults", ["generation"] = generation, ["started"] = JsonValue.Create(run.Started), ["rows"] = rows });
        }
    }

    private void SendHistory(JsonElement message)
    {
        var rows = new JsonArray();
        lock (sync)
        {
            if (message.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                foreach (var item in ids.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Take(8))
                    foreach (var row in HistoryFor(item.GetString()!)) rows.Add(row);
            Send(new JsonObject { ["kind"] = "speedHistory", ["generation"] = generation, ["history"] = rows });
        }
    }

    private JsonArray HistoryFor(string id, int count = 60)
    {
        var rows = new JsonArray();
        if (!speedHistory.TryGetValue(id, out var history)) return rows;
        foreach (var row in history.Where(row => row.At >= DateTime.UtcNow.AddDays(-30)).TakeLast(count))
            rows.Add((JsonNode)new JsonObject
            {
                ["id"] = id, ["day"] = row.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["ms"] = row.Result.DelayMs,
                ["speed"] = row.Result.LowConfidence ? null : row.Result.Speed,
                ["success"] = row.Result.Attempts == 0 ? 100 : 100d * row.Result.Passed / row.Result.Attempts
            });
        return rows;
    }

    private JsonArray LineRows()
    {
        var rows = new JsonArray();
        var index = sources.Select((source, i) => (source, i)).ToDictionary(pair => pair.source.Key);
        foreach (var line in lines)
        {
            var measured = delays.TryGetValue(line.Id, out var delay);
            lastReadings.TryGetValue(line.Id, out var current);
            lastDownloads.TryGetValue(line.Id, out var download);
            var result = current?.Result;
            var sampleAge = current is null ? 0 : Math.Max(0, (int)(DateTime.UtcNow - current.At).TotalSeconds);
            var speedAge = download is null ? int.MaxValue : Math.Max(0, (int)(DateTime.UtcNow - download.At).TotalSeconds);
            var (source, sourceIndex) = index[line.SourceKey];
            rows.Add((JsonNode)new JsonObject
            {
                ["id"] = line.Id, ["key"] = line.Id, ["name"] = line.Name, ["type"] = line.Type, ["region"] = line.Region, ["alias"] = line.Alias, ["excluded"] = excluded.Contains(line.Id),
                ["source"] = source.Name, ["sourceIndex"] = sourceIndex, ["ms"] = delay ?? 0, ["ready"] = delay.HasValue,
                ["favorite"] = favorites.Contains(line.Id), ["age"] = sampleAge, ["fail"] = measured && delay is null ? 1 : 0,
                ["tcpSupported"] = line.Config.ContainsKey("server") && line.Config.ContainsKey("port"),
                ["tcp"] = current?.Tcp, ["first"] = result?.FirstMs, ["firstAge"] = sampleAge,
                ["speed"] = speedAge <= 21600 ? download?.Result.Speed : null, ["speedAge"] = speedAge,
                ["speedTest"] = speedStop is not null && batch?.Active == line.Id ? batch.Single ?? "standard" : null,
                ["speedError"] = result?.Error, ["downloadBytes"] = download?.Result.Bytes,
                ["bench"] = new JsonObject
                {
                    ["attempts"] = result?.Attempts ?? (measured ? 1 : 0), ["passed"] = result?.Passed ?? (delay.HasValue ? 1 : 0),
                    ["median"] = delay, ["age"] = sampleAge, ["delayFailed"] = measured && delay is null,
                    ["lowConfidence"] = download?.Result.LowConfidence ?? false, ["lastSpeed"] = download?.Result.Speed,
                    ["lastAge"] = speedAge, ["history"] = HistoryFor(line.Id, 12)
                }
            });
        }
        return rows;
    }

    private static JsonArray Numbers(IEnumerable<double> values)
    {
        var rows = new JsonArray();
        foreach (var value in values) rows.Add((JsonNode?)JsonValue.Create(value));
        return rows;
    }

    private JsonObject SaveSpeed(HashSet<string> ids)
    {
        var history = new JsonArray();
        foreach (var id in ids)
            if (speedHistory.TryGetValue(id, out var recent))
                foreach (var row in recent.Where(row => row.At >= DateTime.UtcNow.AddDays(-30)))
                    history.Add((JsonNode)new JsonObject
                    {
                        ["id"] = id, ["at"] = JsonValue.Create(row.At), ["ms"] = row.Result.DelayMs, ["speed"] = row.Result.Speed,
                        ["low"] = row.Result.LowConfidence, ["attempts"] = row.Result.Attempts, ["passed"] = row.Result.Passed, ["source"] = row.Source
                    });
        return new JsonObject { ["budget"] = speedBudget, ["daily"] = dailyBudget, ["source"] = speedSource,
            ["autoCandidates"] = autoSpeedCandidates, ["autoDay"] = JsonValue.Create(autoBudgetDay), ["autoUsed"] = autoUsedBytes,
            ["custom"] = customDownload, ["latencyColors"] = Numbers(latencyColors), ["downloadColors"] = Numbers(downloadColors), ["history"] = history };
    }

    private void RestoreSpeed(JsonNode? saved)
    {
        if (saved is null) return;
        speedBudget = Math.Clamp(saved["budget"]!.GetValue<int>(), 1, 32);
        dailyBudget = Math.Clamp(saved["daily"]!.GetValue<int>(), 1, 102400);
        autoSpeedCandidates = saved["autoCandidates"]?.GetValue<bool>() ?? false;
        autoBudgetDay = saved["autoDay"]?.GetValue<DateTime>() ?? default;
        autoUsedBytes = Math.Max(saved["autoUsed"]?.GetValue<long>() ?? 0, 0);
        speedSource = saved["source"]!.GetValue<string>();
        customDownload = saved["custom"]!.GetValue<string>();
        latencyColors = saved["latencyColors"]!.AsArray().Select(value => value!.GetValue<double>()).ToArray();
        downloadColors = saved["downloadColors"]!.AsArray().Select(value => value!.GetValue<double>()).ToArray();
        foreach (var value in saved["history"]!.AsArray())
        {
            var row = value!.AsObject();
            var id = row["id"]!.GetValue<string>();
            var at = row["at"]!.GetValue<DateTime>();
            if (at < DateTime.UtcNow.AddDays(-30)) continue;
            if (!speedHistory.TryGetValue(id, out var history)) speedHistory[id] = history = [];
            var result = new SpeedMeasurementResult(row["ms"]?.GetValue<double>(), row["attempts"]!.GetValue<int>(),
                row["passed"]!.GetValue<int>(), null, row["speed"]?.GetValue<double>(), row["low"]!.GetValue<bool>(), 0, null);
            history.Add(new Reading(at, result, row["source"]!.GetValue<string>()));
        }
    }

    private void ConsiderScheduledDownload(DateTime now)
    {
        var interval = StrategyNumber("DownloadMinutes");
        lock (sync)
        {
            if (interval == 0 || speedStop is not null || core is not { } current || routePaused ||
                active is not { } primary || routeQuality.GetValueOrDefault(primary)?.Ready(now) != true) return;
            if (nextScheduledDownload == default) { nextScheduledDownload = now.AddMinutes(interval); return; }
            if (now < nextScheduledDownload) return;
            nextScheduledDownload = now.AddMinutes(interval);
            if (autoBudgetDay != now.Date) { autoBudgetDay = now.Date; autoUsedBytes = 0; }
            var budget = (int)Math.Min((long)speedBudget * MiB, (long)dailyBudget * MiB - autoUsedBytes);
            if (budget < MiB) return;
            var ids = new[] { primary }.Concat(autoSpeedCandidates
                ? BackupOrder().Where(id => routeQuality.GetValueOrDefault(id)?.Ready(now) == true).Take(3)
                : []).Take(Math.Min(4, budget / MiB)).ToArray();
            batch = new Batch(ids, SpeedTestMode.Smart, budget, 0, null, automatic: true);
            speedStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            running = RunSpeedAsync(current, batch, ids, speedStop);
        }
    }
}
