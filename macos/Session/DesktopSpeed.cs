using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private const int MiB = SpeedMeasurement.MiB;
    private const int SpeedViewportLimit = 96;
    private const string DefaultAlternate = "https://cp.cloudflare.com/generate_204";
    private static readonly string[] SourcesForSpeed = ["自动", "Cloudflare", "OVHcloud", "OVHcloud 新加坡", "Hetzner", "自定义"];
    private sealed record Reading(DateTime At, SpeedMeasurementResult Result, int? Tcp = null);
    private sealed record PendingRetry(string Id, int Remaining, string? Error, string Note, int Origin);

    private sealed class Batch(string[] ids, SpeedTestMode mode, int budget, int per, string? single, bool automatic)
    {
        public readonly string[] Ids = ids;
        public readonly SpeedTestMode Mode = mode;
        public int Budget = budget;
        public readonly int Per = per;
        public readonly string? Single = single;
        public readonly bool Automatic = automatic;
        public readonly DateTime Started = DateTime.UtcNow;
        public readonly Dictionary<string, string> Stages = ids.ToDictionary(id => id, _ => "排队");
        public readonly Dictionary<string, Reading> Results = new();
        public readonly List<PendingRetry> Retries = new();
        public string? Active;
        public DateTime? Ended;
        public bool Cancelled, Interrupted, Retrying, UserCancelled, Downloading;
        public int Bytes, DelayDone, ConfirmTotal, ConfirmDone, DownloadTotal, DownloadDone;
        public int SuccessfulDownloads, Reserved, Parallel, Quic;
    }

    // 5.1.2 promotes visible lines within the first few picks, then keeps the queue fair.
    private sealed class PendingQueue(IEnumerable<string> ids)
    {
        private readonly List<string> items = [.. ids];
        private int promoted;

        public int Count => items.Count;
        public string? Peek => items.Count == 0 ? null : items[0];

        public string TakeFirst()
        {
            var id = items[0];
            items.RemoveAt(0);
            return id;
        }

        public string Take(ISet<string>? visible)
        {
            var index = 0;
            if (promoted < 3 && visible is not null)
                for (var slot = 0; slot < items.Count; slot++)
                    if (visible.Contains(items[slot])) { index = slot; break; }
            promoted = index == 0 ? 0 : promoted + 1;
            var next = items[index];
            items.RemoveAt(index);
            return next;
        }
    }

    private Batch? batch;
    private int speedBudget = 8;
    private int dailyBudget = 100;
    private bool autoSpeedCandidates;
    private DateTime autoBudgetDay;
    private bool autoBudgetBlocked;
    public IProfileStore? BudgetStore { get; init; }

    private void LoadAutoBudget()
    {
        if (BudgetStore is null) return;
        try
        {
            var ledger = BudgetStore.Load();
            if (ledger is null)
            {
                if (autoBudgetDay != default) StoreBudget(autoBudgetDay, autoUsedBytes);
                return;
            }
            var used = ledger["used"]?.GetValue<long>() ?? -1;
            var day = ledger["day"]?.GetValue<DateTime>() ?? default;
            if (used < 0 || day == default) throw new InvalidDataException("测速预算记录无效");
            autoBudgetDay = day.Date;
            autoUsedBytes = used;
        }
        catch (Exception error) when (IsProfileError(error) || error is FormatException)
        {
            autoBudgetBlocked = true;
            Publish("自动测速预算记录不可用，已暂停自动下载。");
        }
    }

    private void StoreBudget(DateTime day, long used)
    {
        if (BudgetStore is null) throw new IOException("自动测速预算存储不可用");
        BudgetStore.Save(new JsonObject { ["day"] = JsonValue.Create(day.Date), ["used"] = used });
        autoBudgetDay = day.Date;
        autoUsedBytes = used;
    }

    internal int ReserveAutoBudget(DateTime now)
    {
        if (autoBudgetBlocked || now.Date < autoBudgetDay) return 0;
        var used = now.Date == autoBudgetDay ? autoUsedBytes : 0;
        var limit = (int)Math.Clamp((long)dailyBudget * MiB - used, 0, 8L * MiB);
        if (limit == 0) return 0;
        StoreBudget(now, used + limit);
        return limit;
    }

    internal void SettleAutoBudget(DateTime day, int reserved, int bytes)
    {
        if (autoBudgetDay == day.Date && bytes >= 0 && bytes < reserved)
            StoreBudget(day, autoUsedBytes - (reserved - bytes));
    }
    private long autoUsedBytes;
    private DateTime autoBudgetNotice;
    private DateTime nextScheduledDownload;
    private string speedSource = "自动";
    private string customDownload = "";
    private double[] latencyColors = [80, 150, 250, 400];
    private double[] downloadColors = [.3, 1, 2, 5, 10];
    private readonly Dictionary<string, Reading> lastTcp = new(), lastFirst = new(), lastDelay = new();
    private readonly Dictionary<string, Reading> lastReadings = new();
    private readonly Dictionary<string, Reading> lastDownloads = new();
    private sealed class SpeedDay
    {
        public long Attempts, Passed, Delays, Downloads;
        public double DelaySum, SpeedSum;
    }
    private readonly Dictionary<string, SortedDictionary<DateTime, SpeedDay>> speedHistory = new();
    private readonly SpeedMeasurement.OriginLimits downloadLimits = new();
    private readonly SemaphoreSlim benchmarkGate = new(1, 1);
    private DateTime lastReport;
    private HashSet<string> speedViewportIds = new(StringComparer.Ordinal);
    private DateTime speedViewportUntil;

    private ISet<string>? Visible => DateTime.UtcNow < speedViewportUntil ? speedViewportIds : null;

    // The page sends the ids it can see; the queue only promotes them, it never drops others.
    private void SetSpeedViewport(JsonElement message)
    {
        var visible = new List<string>();
        if (message.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array &&
            ids.GetArrayLength() > 0)
        {
            foreach (var id in ids.EnumerateArray().Take(SpeedViewportLimit))
            {
                if (id.ValueKind != JsonValueKind.String || id.GetString() is not { } value)
                {
                    visible.Clear();
                    break;
                }
                visible.Add(value);
            }
        }
        speedViewportIds = new(visible, StringComparer.Ordinal);
        speedViewportUntil = DateTime.UtcNow.AddSeconds(15);
    }

    private void StartSpeed(JsonElement message, string op)
    {
        lock (sync)
        {
            if (core is null || scanning || speedStop is not null || siteStop is not null)
            {
                Publish("测速通道正忙或节点不可用。");
                return;
            }
            var single = op == "benchmark" ? String(message, "mode") : null;
            if (op == "benchmark" && single is not ("tcp" or "first" or "download" or "standard"))
            {
                Publish("未知测速类型。");
                return;
            }
            var eligible = lines.Where(line => !excluded.Contains(line.Id)).Select(line => line.Id)
                .ToHashSet(StringComparer.Ordinal);
            var ids = single is not null
                ? new[] { String(message, "id") ?? "" }
                : message.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!).Distinct(StringComparer.Ordinal).ToArray()
                    : eligible.ToArray();
            if (ids.Length == 0 || ids.Any(id => !eligible.Contains(id)))
            {
                Publish("请选择当前列表内的线路。");
                return;
            }
            var quick = single is null && (op == "rescan" || Bool(message, "quick"));
            var smart = single is null && !quick && Bool(message, "smart");
            var baseline = single is null && !quick && !smart && Bool(message, "baseline");
            var mode = single == "download" ? SpeedTestMode.Smart
                : single is not null || quick ? SpeedTestMode.Quick
                : smart ? SpeedTestMode.Smart
                : baseline ? SpeedTestMode.Baseline : SpeedTestMode.Deep;
            var per = Int(message, "perMiB");
            per = per is 1 or 2 or 5 ? per : 0;
            var budget = Math.Clamp(speedBudget, 1, 32);
            if (single is null && mode != SpeedTestMode.Quick)
            {
                if (ids.Length > SpeedMeasurement.MaxDownloadSelection)
                {
                    Publish("下载测速请分组进行，每组最多 1024 条。");
                    return;
                }
                if (ids.Length > budget)
                {
                    if (Int(message, "onceMiB") != ids.Length)
                    {
                        Publish("下载预算不足，每条至少需 1 MiB，请减少所选线路或调整预算。");
                        return;
                    }
                    budget = ids.Length;
                }
                if (per != 0) budget = Math.Min(budget, ids.Length * per);
            }
            var bytes = single is not null ? budget * MiB : mode == SpeedTestMode.Quick ? 0 : budget * MiB;
            batch = new Batch(ids, mode, bytes, per * MiB, single, false);
            speedStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            running = RunSpeedAsync(core, batch, speedStop);
        }
    }

    private void CancelSpeed()
    {
        lock (sync)
        {
            if (batch is { } run) run.UserCancelled = true;
            speedStop?.Cancel();
            Report();
        }
    }

    private void Report()
    {
        var now = DateTime.UtcNow;
        if (speedStop is not null && (now - lastReport).TotalMilliseconds < 120) return;
        lastReport = now;
        Publish();
    }

    private async Task RunSpeedAsync(CoreProcess current, Batch run, CancellationTokenSource stop)
    {
        var token = stop.Token;
        var delay = new CoreDelayClient(current.Control, probeTimeout * 1000);
        try
        {
            if (run.Automatic) await RunScheduledAsync(current, run, token).ConfigureAwait(false);
            else if (run.Single is { } single) await RunSingleAsync(current, run, single, delay, token).ConfigureAwait(false);
            else await RunQueueAsync(current, run, delay, stop, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (IsSpeedFailure(error) || error is OperationCanceledException)
        {
            run.Interrupted = true;
            if (error is IOException) Publish(error.Message);
        }
        finally
        {
            string? summary;
            lock (sync)
            {
                run.Cancelled = run.UserCancelled && stop.IsCancellationRequested;
                run.Interrupted |= !run.Cancelled && run.Results.Count < run.Stages.Count;
                foreach (var id in run.Ids.Where(id => run.Stages[id] is not ("完成" or "失败" or "部分成功" or "样本不足")))
                    run.Stages[id] = run.Cancelled ? "已取消" : "中断";
                run.Ended = DateTime.UtcNow;
                run.Active = null;
                run.Parallel = 0;
                run.Quic = 0;
                run.Downloading = false;
                speedStop = null;
                summary = run.Automatic ? null : QueueSummary(run);
                if (run.Automatic && autoBudgetBlocked)
                    summary = "自动测速额度存取失败，已暂停自动下载。";
            }
            stop.Dispose();
            SaveAndPublish(summary);
        }
    }

    private static string QueueSummary(Batch run)
    {
        var partial = run.Stages.Values.Count(stage => stage == "部分成功");
        var failed = run.Stages.Values.Count(stage => stage == "失败");
        var insufficient = run.Stages.Values.Count(stage => stage == "样本不足");
        var done = run.Results.Count + "/" + run.Stages.Count;
        if (run.Interrupted) return "测速中断 · 已处理 " + done + " 条，可继续未完成项";
        if (run.Cancelled) return "测速队列已取消 · 处理 " + done + " 条；部分成功 " + partial + " 条；失败 " + failed + " 条";
        return "测速队列已完成 · " + done + " 条；样本不足 " + insufficient + " 条；部分成功 " + partial + " 条；失败 " + failed + " 条";
    }

    private async Task RunSingleAsync(CoreProcess current, Batch run, string mode, CoreDelayClient delay,
        CancellationToken token)
    {
        var id = run.Ids[0];
        var line = LineOf(id);
        if (line is null)
        {
            lock (sync) Finish(run, id, null, "线路不可用，已跳过");
            return;
        }
        lock (sync)
        {
            run.Active = id;
            run.Stages[id] = mode is "tcp" or "first" or "download" ? "单项测速" : "测延迟";
            Report();
        }
        SpeedMeasurementResult result;
        int? tcp = null;
        switch (mode)
        {
            case "tcp":
                (tcp, result) = await TcpAsync(line, token).ConfigureAwait(false);
                break;
            case "first":
                var (firstMs, firstError) = await FirstAsync(current, id, MeasurementTarget, token).ConfigureAwait(false);
                result = new SpeedMeasurementResult(null, 0, 0, firstMs, null, false, 0, firstError);
                break;
            case "download":
                result = await DownloadOnlyAsync(current, run, id, token).ConfigureAwait(false);
                break;
            default:
                var sample = await SpeedMeasurement.DelayAsync(run.Mode, screen: false, line.Type, 0, probeTimeout,
                    ct => delay.MeasureAsync(id, MeasurementTarget, ct), token).ConfigureAwait(false);
                result = new SpeedMeasurementResult(sample.MedianMs, sample.Attempts, sample.Passed, null, null, false, 0,
                    sample.Error)
                { Note = sample.Note ?? "", DelayFailed = sample.DelayFailed };
                break;
        }
        lock (sync)
        {
            RecordResult(run, id, result, tcp);
            Finish(run, id, result, result.Error, downloaded: result.Speed is not null);
            Report();
        }
    }

    private async Task<(int? Ms, SpeedMeasurementResult Result)> TcpAsync(Line line, CancellationToken token)
    {
        if (!SpeedMeasurement.SupportsTcp(line.Type))
            return (null, new SpeedMeasurementResult(null, 0, 0, null, null, false, 0, "该协议不适用 TCP 入口检测"));
        if (core?.TunActive == true)
            return (null, new SpeedMeasurementResult(null, 0, 0, null, null, false, 0, "TUN 可能改变入口路径，已跳过 TCP 直测"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        var watch = Stopwatch.StartNew();
        try
        {
            var ips = await Dns.GetHostAddressesAsync((string)line.Config["server"], deadline.Token).ConfigureAwait(false);
            using var socket = new TcpClient();
            watch.Restart();
            await socket.ConnectAsync(ips,
                Convert.ToInt32(line.Config["port"], CultureInfo.InvariantCulture), deadline.Token).ConfigureAwait(false);
            return (Math.Max(1, (int)watch.ElapsedMilliseconds),
                new SpeedMeasurementResult(null, 0, 0, null, null, false, 0, null));
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException
            or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            token.ThrowIfCancellationRequested();
            return (null, new SpeedMeasurementResult(null, 0, 0, null, null, false, 0, "TCP 连接未建立"));
        }
    }

    private async Task<SpeedMeasurementResult> DownloadOnlyAsync(CoreProcess current, Batch run, string id,
        CancellationToken token, int? limit = null)
    {
        var (choice, custom) = DownloadChoice(run.Mode);
        var reading = new DownloadReading();
        double? speed = null;
        string? error = null;
        lock (sync)
        {
            run.Stages[id] = "测下载";
            run.Downloading = true;
            Report();
        }
        try
        {
            speed = await WithBenchmarkAsync(current, id, client => SpeedMeasurement.SampleAsync(client, reading,
                limit ?? run.Budget, new SpeedMeasurement.DownloadOptions(choice, custom), downloadLimits, token), token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { error = "测速超时"; }
        catch (Exception failure) when (IsSpeedFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            error = "测速失败 · " + Short(failure);
        }
        finally
        {
            lock (sync)
            {
                run.Downloading = false;
                run.Bytes += Math.Max(reading.TotalBytes, 0);
            }
        }
        return new SpeedMeasurementResult(null, 0, 0, null, speed, reading.LowConfidence, reading.TotalBytes, error)
        {
            Source = speed.HasValue ? SpeedMeasurement.Label(reading.Source, custom) : "",
            BodyMs = reading.BodyMs,
            DownloadFirst = reading.DownloadFirst,
            LongestGap = reading.LongestGap,
            Note = reading.Note,
            DownloadFailed = !speed.HasValue
        };
    }

    private async Task RunQueueAsync(CoreProcess current, Batch run, CoreDelayClient delay, CancellationTokenSource stop,
        CancellationToken token)
    {
        var limit = Math.Clamp(probeParallel, 2, 24);
        var budget = new SpeedMeasurement.ProbeBudget();
        string[] order;
        lock (sync) order = OrderQueue(run);
        var pending = new PendingQueue(order);
        var running = new List<(Task Task, bool Hysteria)>();
        var deferred = new Queue<string>();
        var quic = 0;
        var checkedAt = 0;
        try
        {
            while (pending.Count > 0 || deferred.Count > 0 || running.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                // A few offline routes must not shrink the whole queue down to two slots.
                run.Parallel = Math.Max(Math.Min(4, limit), budget.Limit(limit));
                while (running.Count < run.Parallel)
                {
                    // Cap concurrent QUIC handshakes without blocking other protocols behind them.
                    if (quic >= 2)
                        while (pending.Peek is { } head && IsHysteria(head)) deferred.Enqueue(pending.TakeFirst());
                    string id;
                    if (quic < 2 && deferred.Count > 0) id = deferred.Dequeue();
                    else if (pending.Count > 0) id = quic >= 2 ? pending.TakeFirst() : pending.Take(Visible);
                    else break;
                    var hysteria = IsHysteria(id);
                    if (hysteria) quic++;
                    running.Add((DelayLineAsync(run, delay, id, budget, limit, token), hysteria));
                }
                run.Quic = quic;
                if (running.Count == 0) continue;
                token.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(running.Select(item => item.Task)).ConfigureAwait(false);
                var index = running.FindIndex(item => item.Task == finished);
                quic -= running[index].Hysteria ? 1 : 0;
                running.RemoveAt(index);
                await finished.ConfigureAwait(false);
                if (run.DelayDone - checkedAt >= 12)
                {
                    checkedAt = run.DelayDone;
                    int missed;
                    lock (sync) missed = run.Stages.Values.Count(stage => stage == "等待复核");
                    if (missed * 3 >= checkedAt * 2)
                        await VerifyNetworkPathAsync(current, token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            run.Quic = 0;
            if (running.Count > 0)
            {
                // Draining probes must not replace the original failure.
                stop.Cancel();
                try { await Task.WhenAll(running.Select(item => item.Task)).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        token.ThrowIfCancellationRequested();
        await ConfirmMissesAsync(run, delay, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await DownloadAllAsync(current, run, token).ConfigureAwait(false);
    }

    private async Task DelayLineAsync(Batch run, CoreDelayClient delay, string id, SpeedMeasurement.ProbeBudget budget,
        int limit, CancellationToken token)
    {
        var line = LineOf(id);
        if (line is null)
        {
            lock (sync) Finish(run, id, null, "线路不可用，已跳过");
            return;
        }
        lock (sync)
        {
            run.Stages[id] = "测延迟";
            Report();
        }
        var recent = RecentMedian(id);
        DelaySample sample;
        try
        {
            sample = await SpeedMeasurement.DelayAsync(run.Mode, screen: run.Mode is SpeedTestMode.Quick or SpeedTestMode.Smart, line.Type, recent, probeTimeout,
                ct => delay.MeasureAsync(id, MeasurementTarget, ct), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            sample = new DelaySample(1, [], "延迟测速超时", null);
        }

        var result = new SpeedMeasurementResult(sample.MedianMs, sample.Attempts, sample.Passed, null, null, false, 0,
            sample.Error)
        { Note = sample.Note ?? "", DelayFailed = sample.DelayFailed };
        lock (sync)
        {
            budget.Observe(sample.Passed >= 2 && sample.Passed == sample.Attempts && sample.MedianMs is < 1_500, limit);
            run.DelayDone++;
            RecordResult(run, id, result);
            if (sample.Passed == 0) run.Stages[id] = "等待复核";
            else if (run.Mode == SpeedTestMode.Quick) Finish(run, id, result, result.Error);
            else run.Stages[id] = "等待下载";
            Report();
        }
    }

    private async Task ConfirmMissesAsync(Batch run, CoreDelayClient delay, CancellationToken token)
    {
        string[] misses;
        lock (sync)
        {
            // Recheck complete misses once the competing delay probes have drained.
            misses = run.Ids.Where(id => run.Stages[id] == "等待复核")
                .OrderBy(id => IsHysteria(id) ? 1 : 0).ToArray();
            run.ConfirmTotal = misses.Length;
        }
        if (misses.Length == 0) return;
        var next = 0;
        async Task Review()
        {
            while (true)
            {
                string id;
                lock (sync)
                {
                    if (next >= misses.Length) return;
                    id = misses[next++];
                }
                await ConfirmAsync(run, id, delay, token).ConfigureAwait(false);
            }
        }
        // Two workers keep the next confirmation moving even when one route uses the full timeout.
        await Task.WhenAll(Enumerable.Range(0, Math.Min(misses.Length, 2)).Select(_ => Review())).ConfigureAwait(false);
    }

    private async Task ConfirmAsync(Batch run, string id, CoreDelayClient delay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var line = LineOf(id);
        if (line is null)
        {
            lock (sync) Finish(run, id, null, "线路不可用，已跳过复核");
            return;
        }
        lock (sync)
        {
            run.Stages[id] = "复核延迟";
            Report();
        }
        if (line.Type == "hysteria2")
        {
            DateTime probed;
            lock (sync) probed = lastReadings.TryGetValue(id, out var last) ? last.At : DateTime.UtcNow;
            var rest = TimeSpan.FromSeconds(3) - (DateTime.UtcNow - probed);
            if (rest > TimeSpan.Zero)
                await Task.Delay(rest > TimeSpan.FromSeconds(3) ? TimeSpan.FromSeconds(3) : rest, token).ConfigureAwait(false);
        }
        var attempts = 0;
        var milliseconds = 0;
        do
        {
            attempts++;
            milliseconds = await TryDelayAsync(delay, id, token).ConfigureAwait(false);
        } while (milliseconds <= 0 && attempts < 4);
        var result = new SpeedMeasurementResult(milliseconds > 0 ? milliseconds : null, attempts,
            milliseconds > 0 ? 1 : 0, null, null, false, 0,
            milliseconds > 0 ? "复核有响应，仅成功 1/" + attempts + " 次" : "复核后仍无响应")
        { DelayFailed = milliseconds <= 0 };
        if (milliseconds <= 0 && AlternateTarget() is { } alternate)
        {
            // Keep different targets out of the primary median and ranking.
            var reachable = await TryMeasureAsync(delay, id, alternate, token).ConfigureAwait(false);
            result = result with
            {
                AlternateMs = reachable,
                Error = reachable > 0 ? "主测试地址无响应，备用地址可达" : "主、备用测试地址均未确认响应"
            };
        }
        lock (sync)
        {
            run.ConfirmDone++;
            RecordResult(run, id, result);
            if (run.Mode == SpeedTestMode.Quick || run.Mode == SpeedTestMode.Smart && result.DelayFailed && result.AlternateMs == 0)
                Finish(run, id, result, result.Error);
            else run.Stages[id] = "等待下载";
            Report();
        }
    }

    private async Task DownloadAllAsync(CoreProcess current, Batch run, CancellationToken token)
    {
        string[] downloads;
        lock (sync)
        {
            downloads = run.Ids.Where(id => run.Stages[id] == "等待下载")
                .OrderBy(id => lastReadings.GetValueOrDefault(id)?.Result.DelayFailed == true ? 1 : 0).ToArray();
            run.DownloadTotal = run.DownloadDone + run.Retries.Count + downloads.Length;
        }
        if (downloads.Length == 0) return;
        var remaining = downloads.Length;
        foreach (var id in downloads)
            await MeasureDownloadAsync(current, run, id, remaining--, token).ConfigureAwait(false);
        lock (sync) run.Retrying = true;
        var spare = run.Budget - run.Bytes - run.Reserved;
        PendingRetry[] retries;
        lock (sync) retries = run.Retries.ToArray();
        foreach (var item in retries)
        {
            token.ThrowIfCancellationRequested();
            // Reclaim unused bytes from short partial reads before retrying.
            var extra = Math.Min(spare, Math.Max(0, MiB - item.Remaining));
            spare -= extra;
            await MeasureDownloadAsync(current, run, item.Id, 0, token, item.Remaining + extra, item).ConfigureAwait(false);
        }
    }

    private async Task MeasureDownloadAsync(CoreProcess current, Batch run, string id, int remaining,
        CancellationToken token, int? shareOverride = null, PendingRetry? retry = null)
    {
        var line = LineOf(id);
        if (line is null)
        {
            lock (sync) Finish(run, id, null, retry is null ? "线路不可用，已跳过剩余项目" : "线路不可用，已跳过重试");
            return;
        }
        var share = shareOverride ?? Share(run, remaining);
        if (run.Per > 0) share = Math.Min(share, run.Per);
        if (share <= 0)
        {
            lock (sync) Finish(run, id, null, "下载预算不足");
            return;
        }
        Reading? previous;
        lock (sync) previous = lastReadings.GetValueOrDefault(id);
        var delay = previous?.Result;
        var error = delay?.Error;
        double? firstMs = null;
        var smart = run.Mode == SpeedTestMode.Smart;
        lock (sync) run.Active = id;
        if (!smart)
        {
            lock (sync)
            {
                run.Stages[id] = "测响应";
                Report();
            }
            var (measured, failure) = await FirstAsync(current, id, MeasurementTarget, token).ConfigureAwait(false);
            firstMs = measured;
            if (failure is not null) error = Append(error, failure);
        }
        lock (sync)
        {
            run.Stages[id] = "测下载";
            run.Downloading = true;
            Report();
        }
        var reading = new DownloadReading();
        var (choice, custom) = DownloadChoice(run.Mode);
        double? speed = null;
        string? failureText = null;
        try
        {
            var adaptive = smart;
            var options = new SpeedMeasurement.DownloadOptions(choice, custom, Preferred(id, retry), adaptive,
                adaptive && run.DownloadTotal > 1 && !run.Retrying, adaptive && run.Retrying);
            speed = await WithBenchmarkAsync(current, id, client => SpeedMeasurement.SampleAsync(client, reading, share,
                options, downloadLimits, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { failureText = "测速超时"; }
        catch (Exception failure) when (IsSpeedFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            failureText = "测速失败 · " + Short(failure);
        }
        finally
        {
            lock (sync)
            {
                run.Downloading = false;
                run.Bytes += Math.Max(reading.TotalBytes, 0);
            }
        }
        var note = reading.Note;
        lock (sync)
        {
            if (failureText is not null) error = Append(error, failureText);
            if (retry is not null)
                note = retry.Note + "；队尾重试" + (speed.HasValue ? "成功" : "失败") +
                    (note.Length == 0 ? "" : "；" + note);
            if (reading.Retry && smart && retry is null)
            {
                // Keep the unread remainder for the queue tail instead of spending it here.
                var left = Math.Max(0, share - reading.TotalBytes);
                run.Reserved += left;
                run.Retries.Add(new PendingRetry(id, left, error, note,
                    (Array.IndexOf(SpeedMeasurement.SourceNames, reading.Source) + 1) % SpeedMeasurement.AutomaticSources));
                run.Stages[id] = "等待重试";
                Report();
                return;
            }
            var result = new SpeedMeasurementResult(delay?.DelayMs, delay?.Attempts ?? 0, delay?.Passed ?? 0, firstMs,
                speed, reading.LowConfidence, reading.TotalBytes, error)
            {
                Source = speed.HasValue ? SpeedMeasurement.Label(reading.Source, custom) : "",
                BodyMs = reading.BodyMs,
                DownloadFirst = reading.DownloadFirst,
                LongestGap = reading.LongestGap,
                Note = note,
                AlternateMs = delay?.AlternateMs ?? 0,
                DelayFailed = delay?.DelayFailed ?? false,
                DownloadFailed = !speed.HasValue
            };
            run.DownloadDone++;
            if (speed.HasValue && !reading.LowConfidence) run.SuccessfulDownloads++;
            RecordResult(run, id, result);
            Finish(run, id, result, error, downloaded: speed.HasValue);
            Report();
        }
    }

    private static int Share(Batch run, int remaining)
    {
        if (remaining <= 0) return 0;
        var left = run.Budget - run.Bytes - run.Reserved;
        return left <= 0 ? 0 : left / remaining;
    }

    private Reading RecordResult(Batch run, string id, SpeedMeasurementResult result, int? tcp = null)
    {
        var reading = new Reading(DateTime.UtcNow, result, tcp);
        lastReadings[id] = reading;
        if (result.DelayMs is { } delay) delays[id] = (int)Math.Round(delay);
        else if (result.Attempts > 0) delays[id] = null;
        if (result.Speed is not null || result.DownloadFailed) lastDownloads[id] = reading;
        if (tcp != null || run.Single == "tcp") lastTcp[id] = reading;
        if (result.FirstMs != null || run.Single == "first") lastFirst[id] = reading;
        if (result.Attempts > 0)
        {
            lastDelay[id] = reading;
            if (routeQuality.TryGetValue(id, out var quality)) quality.SetManualMedian(delays[id] ?? 0, reading.At);
        }

        return reading;
    }

    private SpeedDay DayFor(string key, DateTime day)
    {
        if (!speedHistory.TryGetValue(key, out var history))
        {
            if (speedHistory.Count >= 1024) speedHistory.Remove(speedHistory.MinBy(pair => pair.Value.Last().Key).Key);
            speedHistory[key] = history = new();
        }
        while (history.Count > 0 && history.First().Key < DateTime.UtcNow.Date.AddDays(-29))
            history.Remove(history.First().Key);
        if (!history.TryGetValue(day, out var sample)) history[day] = sample = new();
        return sample;
    }

    private void AddHistory(string id, Reading reading)
    {
        if (LineOf(id) is not { } line) return;
        var day = DayFor(line.Identity, reading.At.Date);
        var result = reading.Result;
        day.Attempts += result.Attempts;
        day.Passed += result.Passed;
        if (result.DelayMs is { } delay) { day.Delays++; day.DelaySum += delay; }
        if (!result.LowConfidence && result.Speed is { } speed) { day.Downloads++; day.SpeedSum += speed; }
    }

    private void Finish(Batch run, string id, SpeedMeasurementResult? result, string? error, bool downloaded = false)
    {
        var row = result ?? new SpeedMeasurementResult(null, 0, 0, null, null, false, 0, error);
        var partial = !string.IsNullOrEmpty(error) &&
            (row.Passed > 0 || row.AlternateMs > 0 || downloaded);
        run.Stages[id] = partial ? "部分成功"
            : !string.IsNullOrEmpty(error) ? "失败"
            : downloaded && row.LowConfidence ? "样本不足"
            : "完成";
        var completed = new Reading(DateTime.UtcNow, row with { Error = error });
        run.Results[id] = completed;
        if (row.Attempts > 0 || row.Speed is not null) AddHistory(id, completed);
        if (run.Ids.Length <= 8) Publish(); else Report();
    }

    private string[] OrderQueue(Batch run)
    {
        if (run.Mode == SpeedTestMode.Quick) return [.. run.Ids];
        // Lines with a fresh good median start first, matching the 5.1.2 ordering.
        return [.. run.Ids.OrderBy(id => FreshMedian(id) ?? double.MaxValue)];
    }

    private double? FreshMedian(string id) =>
        lastReadings.TryGetValue(id, out var reading) && reading.Result.Passed >= 2 &&
        reading.Result.DelayMs is { } median && DateTime.UtcNow - reading.At <= SpeedMeasurement.DelayFreshness
            ? median : null;

    private int RecentMedian(string id)
    {
        if (!routeQuality.TryGetValue(id, out var quality) || quality.ConsecutiveSuccesses < 2) return 0;
        if (lastReadings.TryGetValue(id, out var reading) && reading.Result.DelayMs is { } median &&
            DateTime.UtcNow - reading.At <= SpeedMeasurement.DelayFreshness) return (int)Math.Round(median);
        return quality.LastMs > 0 ? quality.LastMs : 0;
    }

    private int Preferred(string id, PendingRetry? retry)
    {
        if (retry is not null) return retry.Origin;
        if (!lastDownloads.TryGetValue(id, out var last) || last.Result.LowConfidence ||
            last.Result.Source.Length == 0 || DateTime.UtcNow - last.At > SpeedMeasurement.SpeedFreshness) return 0;
        var index = Array.IndexOf(SpeedMeasurement.SourceNames, last.Result.Source);
        return index > 0 && index < SpeedMeasurement.AutomaticSources ? index : 0;
    }

    private (string Choice, string Custom) DownloadChoice(SpeedTestMode mode)
    {
        if (downloadFixture is { } fixture) return ("自定义", fixture.AbsoluteUri);
        var source = speedSource == "自动" && mode == SpeedTestMode.Baseline ? "OVHcloud" : speedSource;
        return (source, source == "自定义" ? customDownload : "");
    }

    private async Task<T> WithBenchmarkAsync<T>(CoreProcess current, string id, Func<HttpClient, Task<T>> action,
        CancellationToken token)
    {
        // The Core benchmark group is shared, so every routed stage runs one at a time.
        await benchmarkGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var client = await current.OpenBenchmarkAsync(id, token).ConfigureAwait(false);
            return await action(client).ConfigureAwait(false);
        }
        finally { benchmarkGate.Release(); }
    }

    private async Task<(double? Ms, string? Error)> FirstAsync(CoreProcess current, string id, Uri uri,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var watch = Stopwatch.StartNew();
        try
        {
            var status = await WithBenchmarkAsync(current, id, async client =>
            {
                watch.Restart();
                using var request = new HttpRequestMessage(HttpMethod.Head, uri);
                using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    deadline.Token).ConfigureAwait(false);
                return reply.StatusCode;
            }, token).ConfigureAwait(false);
            return status == HttpStatusCode.NoContent
                ? (Math.Max(1, watch.Elapsed.TotalMilliseconds), null)
                : (null, "首次请求未返回 204（HTTP " + (int)status + "）");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return (null, "首次响应超时"); }
        catch (Exception failure) when (IsSpeedFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            return (null, "首次响应失败 · " + Short(failure));
        }
    }

    private async Task<int> TryDelayAsync(CoreDelayClient client, string id, CancellationToken token)
    {
        try { return await client.MeasureAsync(id, MeasurementTarget, token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
    }

    private async Task<int> TryMeasureAsync(CoreDelayClient client, string id, Uri uri, CancellationToken token)
    {
        try { return await client.MeasureAsync(id, uri, token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or InvalidDataException)
        {
            token.ThrowIfCancellationRequested();
            return 0;
        }
    }

    private Uri? AlternateTarget()
    {
        var text = strategy["AlternateUrl"]!.GetValue<string>();
        if (text.Length == 0)
        {
            // A configured primary without an alternate keeps the primary-only verdict.
            if (!allowMaintenance || strategy["TestUrl"]!.GetValue<string>().Length != 0) return null;
            text = DefaultAlternate;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var alternate)) return null;
        var primary = MeasurementTarget;
        return string.Equals(primary.IdnHost.TrimEnd('.'), alternate.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)
            ? null : alternate;
    }

    private bool IsHysteria(string id) => LineOf(id)?.Type == "hysteria2";

    private Line? LineOf(string id) => lineIndex.GetValueOrDefault(id);

    private static bool IsSpeedFailure(Exception error) =>
        error is HttpRequestException or IOException or InvalidDataException or SocketException or JsonException
            or InvalidOperationException or ObjectDisposedException or FormatException or OverflowException
            or TimeoutException;

    private static string Short(Exception error) => error switch
    {
        HttpRequestException { StatusCode: not null } http => "HTTP " + (int)http.StatusCode.Value,
        _ when !string.IsNullOrWhiteSpace(error.Message) =>
            error.Message.Length <= 160 ? error.Message : error.Message[..160],
        _ => error.GetType().Name
    };

    private static string? Append(string? current, string next) =>
        string.IsNullOrWhiteSpace(current) ? next : current + "；" + next;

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
                (source == "自定义" || download != "") && !ValidDownload(download)) throw new InvalidDataException("测速设置无效");
            var latency = ReadColors(message, "latencyColors", latencyColors);
            var speed = ReadColors(message, "downloadColors", downloadColors);
            var previous = (speedBudget, dailyBudget, speedSource, customDownload, autoSpeedCandidates, latencyColors, downloadColors);
            speedBudget = mib; dailyBudget = daily; speedSource = source; customDownload = download;
            autoSpeedCandidates = Bool(message, "autoCandidates");
            latencyColors = latency; downloadColors = speed;
            SaveAndPublish("测速设置已保存。", () =>
                (speedBudget, dailyBudget, speedSource, customDownload, autoSpeedCandidates, latencyColors, downloadColors) = previous);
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
        if (key == "latencyColors" && values.Any(value => value != Math.Truncate(value) || value > 60000))
            throw new InvalidDataException("延迟分档需要 1–60000 毫秒的整数");
        if (values.Any(value => value <= 0 || !double.IsFinite(value)) || values.Zip(values.Skip(1)).Any(pair => pair.First >= pair.Second))
            throw new InvalidDataException("颜色阈值需严格递增");
        return values;
    }

    private JsonObject SpeedState() => new()
    {
        ["source"] = speedSource,
        ["downloadUrl"] = customDownload,
        ["latencyColors"] = Numbers(latencyColors),
        ["downloadColors"] = Numbers(downloadColors),
        ["budgetMiB"] = Math.Clamp(speedBudget, 1, 32),
        ["minMiB"] = 1,
        ["maxMiB"] = 32,
        ["maxSelection"] = lines.Length,
        ["maxDownloadSelection"] = SpeedMeasurement.MaxDownloadSelection,
        ["autoBudgetMiB"] = dailyBudget,
        ["autoCandidates"] = autoSpeedCandidates,
        ["autoUsedBytes"] = autoBudgetDay == DateTime.UtcNow.Date ? autoUsedBytes : 0,
        ["autoBudgetError"] = autoBudgetBlocked,
        ["parallel"] = batch?.Parallel ?? 0,
        ["queue"] = Queue()
    };

    private JsonNode? Queue()
    {
        if (batch is not { } run) return null;
        var stages = new JsonObject();
        foreach (var pair in run.Stages) stages[pair.Key] = pair.Value;
        return new JsonObject
        {
            ["quick"] = run.Mode == SpeedTestMode.Quick,
            ["smart"] = run.Mode == SpeedTestMode.Smart,
            ["baseline"] = run.Mode == SpeedTestMode.Baseline,
            ["automatic"] = run.Automatic,
            ["running"] = speedStop is not null,
            ["cancelling"] = speedStop?.IsCancellationRequested ?? false,
            ["cancelled"] = run.Cancelled,
            ["interrupted"] = run.Interrupted,
            ["started"] = JsonValue.Create(run.Started),
            ["ended"] = JsonNodes.Value(run.Ended),
            ["total"] = run.Stages.Count,
            ["done"] = run.Results.Count,
            ["delayDone"] = run.DelayDone,
            ["confirmTotal"] = run.ConfirmTotal,
            ["confirmDone"] = run.ConfirmDone,
            ["downloadTotal"] = run.DownloadTotal,
            ["downloadDone"] = run.DownloadDone,
            ["successfulDownloads"] = run.SuccessfulDownloads,
            ["active"] = run.Active,
            ["failed"] = run.Stages.Values.Count(stage => stage == "失败"),
            ["partial"] = run.Stages.Values.Count(stage => stage == "部分成功"),
            ["insufficient"] = run.Stages.Values.Count(stage => stage == "样本不足"),
            ["retrying"] = run.Retrying,
            ["hy2"] = run.Quic,
            ["parallel"] = run.Parallel,
            ["capacity"] = run.Parallel,
            ["limit"] = Math.Clamp(probeParallel, 2, 24),
            ["bytes"] = run.Bytes,
            ["budget"] = run.Budget,
            ["per"] = run.Per / MiB,
            ["stages"] = stages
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
                var r = pair.Value.Result;
                rows[pair.Key] = new JsonObject
                {
                    ["ms"] = r.DelayMs,
                    ["speed"] = r.Speed,
                    ["low"] = r.LowConfidence,
                    ["source"] = r.Source,
                    ["error"] = r.Error,
                    ["at"] = JsonValue.Create(pair.Value.At)
                };
            }
            Send(new JsonObject
            {
                ["kind"] = "speedResults",
                ["generation"] = generation,
                ["started"] = JsonValue.Create(run.Started),
                ["rows"] = rows
            });
        }
    }

    private void SendHistory(JsonElement message)
    {
        var rows = new JsonArray();
        lock (sync)
        {
            if (message.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
                foreach (var item in ids.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Take(8))
                    foreach (var row in HistoryFor(item.GetString()!)) rows.Add(row?.DeepClone());
            Send(new JsonObject { ["kind"] = "speedHistory", ["generation"] = generation, ["history"] = rows });
        }
    }

    private JsonArray HistoryFor(string id, int count = 30, string? key = null)
    {
        var rows = new JsonArray();
        key ??= lines.FirstOrDefault(line => line.Id == id)?.Identity;
        if (key is null || !speedHistory.TryGetValue(key, out var history)) return rows;
        var today = DateTime.UtcNow.Date;
        foreach (var day in history.Reverse().Where(item => item.Key >= today.AddDays(-29) && item.Key <= today).Take(count))
        {
            var sample = day.Value;
            long attempts = sample.Attempts, passed = sample.Passed;
            double? delay = sample.Delays == 0 ? null : sample.DelaySum / sample.Delays;
            double? speed = sample.Downloads == 0 ? null : sample.SpeedSum / sample.Downloads;
            rows.Add((JsonNode)new JsonObject
            {
                ["id"] = id,
                ["day"] = day.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["ms"] = delay.HasValue ? JsonValue.Create(Math.Round(delay.Value, 1)) : null,
                ["speed"] = speed.HasValue ? JsonValue.Create(Math.Round(speed.Value, 3)) : null,
                ["success"] = attempts == 0 ? 0 : Math.Round(100d * passed / attempts, 1)
            });
        }
        return rows;
    }

    private JsonArray LineRows()
    {
        ranking.Strategy = (StrategyMode, StrategyNumber("OrdinarySeconds"));
        var rows = new JsonArray();
        var index = sources.Select((source, i) => (source, i)).ToDictionary(pair => pair.source.Key);
        var visible = Visible;
        var now = DateTime.UtcNow;
        var cooldown = StrategyNumber("CooldownMinutes");
        var required = StrategyNumber("RecoverySuccesses");
        foreach (var line in lines)
        {
            var measured = delays.TryGetValue(line.Id, out var delay);
            var quality = routeQuality.GetValueOrDefault(line.Id);
            var track = exitJournal.GetValueOrDefault(line.Identity);
            lastReadings.TryGetValue(line.Id, out var current);
            lastDownloads.TryGetValue(line.Id, out var download);
            var result = current?.Result;
            var tcp = lastTcp.GetValueOrDefault(line.Id);
            var first = lastFirst.GetValueOrDefault(line.Id);
            var measuredDelay = lastDelay.GetValueOrDefault(line.Id);
            var displayTime = quality?.DisplayAt ?? measuredDelay?.At ?? default;
            var sampleAge = displayTime == default ? -1 : Math.Max(0, (int)(now - displayTime).TotalSeconds);
            var firstAge = first == null ? -1 : Math.Max(0, (int)(now - first.At).TotalSeconds);
            var speedAge = download is null ? int.MaxValue : Math.Max(0, (int)(DateTime.UtcNow - download.At).TotalSeconds);
            var (source, sourceIndex) = index[line.SourceKey];
            var fresh = sampleAge <= (int)SpeedMeasurement.DelayFreshness.TotalSeconds;
            // History stays with the active line, the line being measured and whatever the page shows.
            var show = line.Id == active || batch?.Active == line.Id || visible?.Contains(line.Id) == true || lines.Length <= SpeedViewportLimit;
            rows.Add((JsonNode)new JsonObject
            {
                ["id"] = line.Id,
                ["key"] = line.Id,
                ["name"] = line.Name,
                ["type"] = line.Type,
                ["region"] = line.Region,
                ["rank"] = quality != null ? JsonNodes.Value(ranking.QualityRank(RankLine(line.Id, now, track))) : null,
                ["score"] = JsonNodes.Value(track?.Score),
                ["info"] = line.IsNotice,
                ["cooling"] = track != null && !track.Recovered(now, cooldown, required),
                ["success"] = track is { Attempts: > 0 } ? JsonValue.Create((int)Math.Round(100d * track.Success / track.Attempts)) : null,
                ["jitter"] = track is { Success: > 1 } ? JsonValue.Create(track.Jitter) : null,
                ["history"] = show && quality != null ? Numbers(quality.History.Select(ms => (double)ms)) : null,
                ["alias"] = line.Alias,
                ["excluded"] = excluded.Contains(line.Id),
                ["source"] = source.Name,
                ["sourceIndex"] = sourceIndex,
                ["ms"] = delay ?? 0,
                ["ready"] = quality?.Ready(now) ?? (delay.HasValue && fresh),
                ["favorite"] = favorites.Contains(line.Id),
                ["age"] = sampleAge,
                ["fail"] = quality?.Failures ?? (measured && delay is null ? 1 : 0),
                ["confirmed"] = quality?.ConfirmedFailures ?? 0,
                ["testing"] = speedStop is not null && batch?.Stages.GetValueOrDefault(line.Id) == "测延迟",
                ["tcpSupported"] = core?.TunActive != true && SpeedMeasurement.SupportsTcp(line.Type) && line.Config.ContainsKey("server") && line.Config.ContainsKey("port"),
                ["tcp"] = tcp?.Tcp,
                ["tcpAge"] = tcp == null ? -1 : (int)(now - tcp.At).TotalSeconds,
                ["first"] = firstAge <= SpeedMeasurement.DelayFreshness.TotalSeconds ? first?.Result.FirstMs : null,
                ["firstAge"] = firstAge,
                ["bodyMs"] = download?.Result.BodyMs,
                ["downloadFirst"] = download?.Result.DownloadFirst,
                ["gap"] = download?.Result.LongestGap,
                ["duplicate"] = duplicateReasons.GetValueOrDefault(line.Id),
                ["downloadState"] = download?.Result.DownloadFailed == true ? "下载失败" : download?.Result.LowConfidence == true ? "样本不足" : "",
                ["speed"] = speedAge <= (int)SpeedMeasurement.SpeedFreshness.TotalSeconds ? download?.Result.Speed : null,
                ["speedAge"] = speedAge,
                ["speedTest"] = speedStop is not null && batch?.Active == line.Id ? batch.Single ?? "standard" : null,
                ["speedError"] = result?.Error,
                ["downloadBytes"] = download?.Result.Bytes,
                ["bench"] = new JsonObject
                {
                    ["referenceSpeed"] = measuredDelay?.Result.DelayFailed == true && download?.At >= measuredDelay.At &&
                        speedAge <= SpeedMeasurement.SpeedFreshness.TotalSeconds ? download?.Result.Speed : null,
                    ["attempts"] = measuredDelay?.Result.Attempts ?? (measured ? 1 : 0),
                    ["passed"] = measuredDelay?.Result.Passed ?? (delay.HasValue ? 1 : 0),
                    ["median"] = fresh ? delay : null,
                    ["age"] = sampleAge,
                    ["alternateMs"] = fresh ? measuredDelay?.Result.AlternateMs ?? 0 : 0,
                    ["delayFailed"] = measured && delay is null,
                    ["lowConfidence"] = download?.Result.LowConfidence ?? false,
                    ["lastSpeed"] = download?.Result.Speed,
                    ["sampleSource"] = download?.Result.Source ?? "",
                    ["sampleNote"] = download?.Result.Note ?? "",
                    ["failed"] = download?.Result.DownloadFailed ?? false,
                    ["lastAge"] = speedAge,
                    ["history"] = show ? HistoryFor(line.Id, 12, line.Identity) : new JsonArray()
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

    private JsonObject SaveSpeed(Line[] nodes)
    {
        var history = new JsonArray();
        foreach (var line in nodes.DistinctBy(line => line.Identity))
            if (speedHistory.TryGetValue(line.Identity, out var recent))
                foreach (var (day, row) in recent.Where(row => row.Key >= DateTime.UtcNow.Date.AddDays(-29)))
                    history.Add((JsonNode)new JsonObject
                    {
                        ["id"] = line.Id,
                        ["at"] = JsonValue.Create(day),
                        ["ms"] = row.DelaySum,
                        ["speed"] = row.SpeedSum,
                        ["delays"] = row.Delays,
                        ["downloads"] = row.Downloads,
                        ["attempts"] = row.Attempts,
                        ["passed"] = row.Passed,
                        ["source"] = "daily",
                        ["low"] = false
                    });
        return new JsonObject
        {
            ["budget"] = speedBudget,
            ["daily"] = dailyBudget,
            ["source"] = speedSource,
            ["autoCandidates"] = autoSpeedCandidates,
            ["autoDay"] = JsonValue.Create(autoBudgetDay),
            ["autoUsed"] = autoUsedBytes,
            ["custom"] = customDownload,
            ["latencyColors"] = Numbers(latencyColors),
            ["downloadColors"] = Numbers(downloadColors),
            ["history"] = history
        };
    }

    private void RestoreSpeed(JsonNode? saved, Line[] nodes)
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
        var keys = nodes.ToDictionary(line => line.Id, line => line.Identity);
        foreach (var value in saved["history"]!.AsArray())
        {
            var row = value!.AsObject();
            var id = row["id"]!.GetValue<string>();
            var at = row["at"]!.GetValue<DateTime>();
            if (at.Date < DateTime.UtcNow.Date.AddDays(-29) || at.Date > DateTime.UtcNow.Date ||
                !keys.TryGetValue(id, out var key)) continue;
            var day = DayFor(key, at.Date);
            day.Attempts += row["attempts"]!.GetValue<long>();
            day.Passed += row["passed"]!.GetValue<long>();
            if (row["ms"] is { } ms)
            {
                day.Delays += row["delays"]?.GetValue<long>() ?? 1;
                day.DelaySum += ms.GetValue<double>();
            }
            if (row["speed"] is { } speed && !row["low"]!.GetValue<bool>())
            {
                day.Downloads += row["downloads"]?.GetValue<long>() ?? 1;
                day.SpeedSum += speed.GetValue<double>();
            }
        }
    }

    private async Task RunScheduledAsync(CoreProcess current, Batch run, CancellationToken token)
    {
        run.DownloadTotal = run.Ids.Length;
        foreach (var id in run.Ids)
        {
            var now = DateTime.UtcNow;
            if (token.IsCancellationRequested || current != core || !Connected || DeferDownloads || scene != "standard" ||
                active != run.Ids[0] || routePaused || StrategyNumber("DownloadMinutes") == 0) break;
            if (excluded.Contains(active) || routeQuality.GetValueOrDefault(active)?.Ready(now) != true) break;
            if (id != active && (!autoSpeedCandidates || excluded.Contains(id) ||
                routeQuality.GetValueOrDefault(id)?.Ready(now) != true || !Recovered(id, now))) continue;
            int limit;
            try { limit = ReserveAutoBudget(now); }
            catch (Exception error) when (IsProfileError(error)) { autoBudgetBlocked = true; break; }
            if (limit == 0) { nextScheduledDownload = now.AddMinutes(StrategyNumber("DownloadMinutes")); NotifyAutoBudget(now.Date); break; }
            var before = run.Bytes;
            try
            {
                using var daily = CancellationTokenSource.CreateLinkedTokenSource(token);
                var left = now.Date.AddDays(1) - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                daily.CancelAfter(left);
                lock (sync) { run.Active = id; run.Budget = before + limit; }
                var result = await DownloadOnlyAsync(current, run, id, daily.Token, limit).ConfigureAwait(false);
                if (id == active) nextScheduledDownload = DateTime.UtcNow.AddMinutes(StrategyNumber("DownloadMinutes"));
                lock (sync)
                {
                    run.DownloadDone++;
                    if (result.Speed.HasValue && !result.LowConfidence) run.SuccessfulDownloads++;
                    RecordResult(run, id, result);
                    Finish(run, id, result, result.Error, downloaded: result.Speed.HasValue);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { break; }
            finally
            {
                try { SettleAutoBudget(now, limit, run.Bytes - before); }
                catch (Exception error) when (IsProfileError(error)) { autoBudgetBlocked = true; }
            }
            if (autoBudgetBlocked) break;
            if (autoUsedBytes >= (long)dailyBudget * MiB) { NotifyAutoBudget(now.Date); break; }
        }
    }

    internal void ConsiderScheduledDownload(DateTime now)
    {
        var interval = StrategyNumber("DownloadMinutes");
        lock (sync)
        {
            if (interval == 0 || scanning || importing || (allowMaintenance && !PhysicalNetworkAvailable(core?.TunActive == true))) return;
            if (nextScheduledDownload == default) nextScheduledDownload = now.AddMinutes(interval);
            if (scene != "standard" || !Connected || speedStop is not null || core is not { } current || routePaused ||
                active is not { } primary || routeQuality.GetValueOrDefault(primary)?.Ready(now) != true) return;
            // Automatic downloads are background work: they wait while the link carries live traffic.
            if (ReduceProbes) return;
            if (now < RecoveryUntil || now < nextScheduledDownload || excluded.Contains(primary)) return;
            nextScheduledDownload = now.AddMinutes(1);
            if (autoBudgetBlocked) return;
            var primaryKey = SignatureOf(primary);
            var ids = new[] { primary }.Concat(autoSpeedCandidates
                ? lines.Where(line => !line.IsNotice && line.Identity != primaryKey && !excluded.Contains(line.Id) &&
                    line.Identity.Length != 0 && routeQuality.GetValueOrDefault(line.Id)?.Ready(now) == true &&
                    (exitJournal.GetValueOrDefault(line.Identity)?.Recovered(now, StrategyNumber("CooldownMinutes"),
                        StrategyNumber("RecoverySuccesses")) ?? true))
                    .OrderByDescending(line => exitJournal.GetValueOrDefault(line.Identity)?.Score ?? routeQuality[line.Id].Score).ThenBy(line => routeQuality[line.Id].LastMs)
                    .DistinctBy(line => line.Identity).Take(3).Select(line => line.Id)
                : []).ToArray();
            batch = new Batch(ids, SpeedTestMode.Smart, 0, 0, null, automatic: true);
            speedStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            running = RunSpeedAsync(current, batch, speedStop);
        }
    }

    private void NotifyAutoBudget(DateTime day)
    {
        if (autoBudgetNotice == day) return;
        autoBudgetNotice = day;
        Publish("今日自动下载测速字节预算已用尽 · 手动测速仍可使用。");
    }
}
