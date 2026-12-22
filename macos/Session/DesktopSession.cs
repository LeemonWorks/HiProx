using System.Text.Json;

namespace HiProx.PhaseOne;

public sealed class DesktopSession : IAsyncDisposable
{
    private sealed record Line(string Id, string Name, string Type, Dictionary<string, object> Config);
    private sealed record Pending(string Token, Line[] Lines);
    private sealed class Batch(string[] ids)
    {
        public readonly DateTime Started = DateTime.UtcNow;
        public readonly Dictionary<string, string> Stages = ids.ToDictionary(id => id, _ => "排队");
        public readonly Dictionary<string, int?> Results = new();
        public DateTime? Ended;
        public bool Cancelled;
        public bool Interrupted;
    }

    private readonly string executable;
    private readonly Uri target;
    private readonly SemaphoreSlim commands = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object sync = new();
    private CoreProcess? core;
    private Pending? pending;
    private Line[] lines = [];
    private Batch? batch;
    private Task? running;
    private CancellationTokenSource? speedStop;
    private string layout = "list";
    private string theme = "system";
    private string language = "zh";
    private string? active;
    private int generation = 1;
    private bool importing;
    private volatile bool disposed;
    private bool shutdownComplete;
    private readonly HashSet<string> favorites = new();
    private readonly Dictionary<string, int?> delays = new();
    public event Action<string>? Message;
    public int? CoreProcessId { get { lock (sync) return core?.ProcessId; } }

    public DesktopSession(string executable, Uri? target = null)
    {
        this.executable = executable;
        this.target = target ?? new Uri("https://www.gstatic.com/generate_204");
    }

    public async Task HandleAsync(string json)
    {
        if (disposed || json.Length > 8_200_000) return;
        using var document = JsonDocument.Parse(json);
        var message = document.RootElement;
        if (message.ValueKind != JsonValueKind.Object) return;
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed) return;
            if (String(message, "op") != "ready" && Int(message, "generation") != generation) return;

            switch (String(message, "op"))
            {
                case "ready":
                    Publish();
                    break;
                case "previewImport":
                    Preview(message);
                    break;
                case "commitImport":
                    await CommitAsync(message).ConfigureAwait(false);
                    break;
                case "forgetImport":
                    pending = null;
                    break;
                case "compact":
                    var view = String(message, "view");
                    if (view is "list" or "dense" or "cards") layout = view;
                    Publish();
                    break;
                case "desktop":
                    if (message.TryGetProperty("ui", out var ui) && ui.ValueKind == JsonValueKind.Object)
                    {
                        if (String(ui, "Theme") is "system" or "light" or "dark") theme = String(ui, "Theme")!;
                        if (String(ui, "Language") is "zh" or "en") language = String(ui, "Language")!;
                    }
                    Publish();
                    break;
                case "favorite":
                    lock (sync)
                    {
                        var id = String(message, "id");
                        if (id is not null && lines.Any(line => line.Id == id))
                        {
                            if (!favorites.Add(id)) favorites.Remove(id);
                        }
                        Publish();
                    }
                    break;
                case "rescan":
                case "speedQueue":
                    if (String(message, "op") == "speedQueue" && !Bool(message, "quick"))
                    {
                        Publish("第一阶段支持标准延迟测速和取消。下载测速稍后接入。");
                        break;
                    }
                    StartSpeed(message);
                    break;
                case "speedCancel":
                    lock (sync)
                    {
                        speedStop?.Cancel();
                        Publish();
                    }
                    break;
                case "speedResults":
                    lock (sync)
                    {
                        if (batch is { Ended: not null } last)
                            Send(new { kind = "speedResults", generation, started = last.Started,
                                rows = last.Results.ToDictionary(pair => pair.Key, pair => new { ms = pair.Value, at = last.Ended }) });
                    }
                    break;
                case "monitorView":
                case "speedViewport":
                case "vaultRefresh":
                case "error":
                    break;
                default:
                    Publish("此操作尚未接入第一阶段开发版。");
                    break;
            }
        }
        finally { commands.Release(); }
    }

    private void Preview(JsonElement message)
    {
        pending = null;
        if (running is { IsCompleted: false })
        {
            Intake(message, new { error = "请先取消或完成当前测速。" });
            return;
        }
        if (!message.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            Intake(message, new { error = "请选择文件或粘贴节点配置。" });
            return;
        }
        var parsed = new List<Line>();
        var errors = new List<string>();
        foreach (var item in items.EnumerateArray().Take(32))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (Bool(item, "remote"))
            {
                errors.Add("第一阶段支持本地配置、文件与分享链接。远程订阅下载尚未接入。");
                continue;
            }
            var result = SubscriptionImport.Parse(String(item, "text") ?? "");
            errors.AddRange(result.Errors);
            foreach (var definition in result.Lines)
            {
                var id = $"M{parsed.Count + 1}";
                var name = definition["name"].ToString() ?? id;
                var type = definition["type"].ToString() ?? "";
                // Stable local identifiers also avoid collisions with built-in Core selectors.
                parsed.Add(new Line(id, name, type, new(definition) { ["name"] = id }));
            }
        }
        if (parsed.Count > 0)
            pending = new Pending(Guid.NewGuid().ToString("N"), parsed.ToArray());
        Intake(message, new
        {
            token = pending?.Token,
            rows = parsed.Select(line => new { id = line.Id, name = line.Name, type = line.Type, origin = "本地导入", region = "其他", duplicate = false, filtered = false }).ToArray(),
            errors,
            replace = lines.Length > 0 ? 1 : 0
        });
    }

    private async Task CommitAsync(JsonElement message)
    {
        var stage = pending;
        if (stage is null || stage.Token != String(message, "token"))
        {
            Intake(message, new { error = "预览已过期，请重新预览。" });
            return;
        }
        pending = null;
        lock (sync)
        {
            if (speedStop is not null)
            {
                Intake(message, new { error = "请先取消或完成当前测速。" });
                return;
            }
            importing = true;
            Publish();
        }
        try
        {
            var previous = core;
            var started = await CoreProcess.StartAsync(executable, stage.Lines.Select(line => line.Config).ToArray(), lifetime.Token).ConfigureAwait(false);
            lock (sync)
            {
                core = started;
                lines = stage.Lines;
                active = lines[0].Id;
                batch = null;
                delays.Clear();
                favorites.Clear();
                Intake(message, new { done = true });
                generation++;
            }
            if (previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException)
        {
            Intake(message, new { error = "HiProx Core 启动失败，已有线路保持不变。" });
        }
        finally
        {
            lock (sync)
            {
                importing = false;
                Publish();
            }
        }
    }

    private void StartSpeed(JsonElement message)
    {
        lock (sync)
        {
            if (core is null || speedStop is not null) return;
            var lineIDs = lines.Select(line => line.Id).ToHashSet(StringComparer.Ordinal);
            var ids = message.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!).Where(lineIDs.Contains).Distinct().ToArray()
                : lineIDs.ToArray();
            if (ids.Length == 0) return;
            batch = new Batch(ids);
            speedStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            Publish();
            running = RunSpeedAsync(core, batch, ids, speedStop);
        }
    }

    private async Task RunSpeedAsync(CoreProcess currentCore, Batch current, string[] ids, CancellationTokenSource stop)
    {
        try
        {
            var client = new CoreDelayClient(currentCore.Control);
            await DelayQueue.RunAsync(ids, (id, ct) => client.MeasureAsync(id, target, ct), (id, delay) =>
            {
                lock (sync)
                {
                    if (stop.IsCancellationRequested) return;
                    current.Stages[id] = delay.HasValue ? "完成" : "失败";
                    current.Results[id] = delay;
                    delays[id] = delay;
                    Publish();
                }
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            current.Cancelled = true;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException)
        {
            current.Interrupted = true;
        }
        finally
        {
            lock (sync)
            {
                current.Cancelled |= stop.IsCancellationRequested;
                foreach (var id in ids)
                    if (current.Stages[id] == "排队") current.Stages[id] = current.Cancelled ? "已取消" : "中断";
                current.Ended = DateTime.UtcNow;
                speedStop = null;
                stop.Dispose();
                Publish();
            }
        }
    }

    private void Publish(string? notice = null)
    {
        lock (sync)
        {
            var state = batch;
            var testing = speedStop is not null;
            Send(new
            {
                generation, lineSession = "macos-phase1-" + generation, notice, on = false, dead = core is null,
                system = false, tun = false, busy = importing, speedBusy = false, active,
                networkLabel = "本机代理", port = core?.ProxyPort,
                runtime = new { os = "HiProx Mac 开发版", core = "HiProx Core 1.2.1", web = "WKWebView" },
                ui = new { Theme = theme, Language = language, Color = "#7652da", Density = "standard" },
                settings = new { LineView = layout, Parallel = 12, TimeoutSeconds = 3, Interval = 15, Auto = true, NotifyExit = true, WarnUsage = true },
                strategy = new { Mode = "stable", FailoverFailures = 3 }, backups = Array.Empty<string>(), areas = new[] { "其他" },
                sources = lines.Length == 0 ? [] : new[] { new { name = "本地导入", remote = false, hours = 0 } },
                lines = lines.Select(line =>
                {
                    var measured = delays.TryGetValue(line.Id, out var delay);
                    return new { id = line.Id, key = line.Id, name = line.Name, type = line.Type, region = "其他",
                        source = "本地导入", sourceIndex = 0, ms = delay ?? 0, ready = delay.HasValue,
                        favorite = favorites.Contains(line.Id), age = 0, fail = measured && delay is null ? 1 : 0,
                        bench = new { attempts = measured ? 1 : 0, passed = delay.HasValue ? 1 : 0, median = delay, age = 0,
                            delayFailed = measured && delay is null, history = Array.Empty<int>() } };
                }).ToArray(),
                rules = Array.Empty<string>(), log = Array.Empty<string>(), remoteRuleSets = Array.Empty<string>(),
                health = new { results = Array.Empty<string>(), history = Array.Empty<string>(), interval = 0 },
                websites = new { ready = false, interval = 0, sites = Array.Empty<string>() },
                monitor = new { available = false, rows = Array.Empty<string>(), traffic = Array.Empty<string>() },
                vault = new { snapshots = Array.Empty<string>() },
                speed = new { parallel = testing ? 1 : 0, budgetMiB = 8, maxSelection = int.MaxValue, maxDownloadSelection = 0, auto = new { },
                    queue = state is null ? null : new { quick = true, running = testing, cancelled = state.Cancelled, interrupted = state.Interrupted,
                        cancelling = speedStop?.IsCancellationRequested ?? false, started = state.Started, ended = state.Ended, total = state.Stages.Count,
                        done = state.Results.Count, delayDone = state.Results.Count, failed = state.Results.Values.Count(result => result is null),
                        capacity = 1, limit = 12, stages = state.Stages } }
            });
        }
    }

    private void Intake(JsonElement message, object data) => Send(new { kind = "intake", request = Int(message, "request"), data });
    private void Send(object message) { if (!disposed) Message?.Invoke(JsonSerializer.Serialize(message)); }

    private static string? String(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Int(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : -1;

    private static bool Bool(JsonElement obj, string field) =>
        obj.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.True;

    public async ValueTask DisposeAsync()
    {
        bool cancel;
        lock (sync)
        {
            cancel = !disposed;
            disposed = true;
        }
        if (cancel) lifetime.Cancel();
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if (shutdownComplete) return;
            if (running is not null) await running.ConfigureAwait(false);
            if (core is not null) await core.DisposeAsync().ConfigureAwait(false);
            lock (sync) core = null;
            lifetime.Dispose();
            shutdownComplete = true;
        }
        finally { commands.Release(); }
    }
}
