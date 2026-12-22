using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed class DesktopSession : IAsyncDisposable
{
    private static readonly HashSet<string> HomeWidgets = new(StringComparer.Ordinal)
    {
        "route", "sites", "mode", "health", "traffic", "events", "usage", "apps"
    };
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
    private string homeLayout = "route sites mode health";
    private string? active;
    private string? pinned;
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
                        if (String(ui, "Language") is "zh" or "tw" or "en") language = String(ui, "Language")!;
                        if (String(ui, "Layout") is { Length: <= 140 } requested)
                            homeLayout = string.Join(' ', requested.Split(' ').Where(HomeWidgets.Contains).Distinct());
                    }
                    Publish();
                    break;
                case "manual":
                case "pin":
                    await SwitchAsync(String(message, "id"), String(message, "op") == "pin").ConfigureAwait(false);
                    break;
                case "auto":
                    pinned = null;
                    Publish("已解除主线固定，当前仍为手动切换。");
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
                            Send(new JsonObject
                            {
                                ["kind"] = "speedResults",
                                ["generation"] = generation,
                                ["started"] = JsonValue.Create(last.Started),
                                ["rows"] = ResultRows(last)
                            });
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
            Intake(message, new JsonObject { ["error"] = "请先取消或完成当前测速。" });
            return;
        }
        if (!message.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            Intake(message, new JsonObject { ["error"] = "请选择文件或粘贴节点配置。" });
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
        var rows = new JsonArray();
        foreach (var line in parsed)
            rows.Add((JsonNode?)new JsonObject
            {
                ["id"] = line.Id,
                ["name"] = line.Name,
                ["type"] = line.Type,
                ["origin"] = "本地导入",
                ["region"] = "其他",
                ["duplicate"] = false,
                ["filtered"] = false
            });
        Intake(message, new JsonObject
        {
            ["token"] = pending?.Token,
            ["rows"] = rows,
            ["errors"] = JsonNodes.FromStrings(errors),
            ["replace"] = lines.Length > 0 ? 1 : 0
        });
    }

    private async Task CommitAsync(JsonElement message)
    {
        var stage = pending;
        if (stage is null || stage.Token != String(message, "token"))
        {
            Intake(message, new JsonObject { ["error"] = "预览已过期，请重新预览。" });
            return;
        }
        pending = null;
        lock (sync)
        {
            if (speedStop is not null)
            {
                Intake(message, new JsonObject { ["error"] = "请先取消或完成当前测速。" });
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
                pinned = null;
                batch = null;
                delays.Clear();
                favorites.Clear();
                Intake(message, new JsonObject { ["done"] = true });
                generation++;
            }
            if (previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException)
        {
            Intake(message, new JsonObject { ["error"] = "HiProx Core 启动失败，已有线路保持不变。" });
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

    private async Task SwitchAsync(string? id, bool pin)
    {
        if (id is null || !lines.Any(line => line.Id == id) || core is not { } current)
        {
            Publish("线路尚未就绪。");
            return;
        }
        lock (sync)
        {
            if (speedStop is not null)
            {
                Publish("请先取消或完成当前测速。");
                return;
            }
        }
        try
        {
            var delay = await new CoreDelayClient(current.Control).MeasureAsync(id, target, lifetime.Token).ConfigureAwait(false);
            await current.SelectLineAsync(id, lifetime.Token).ConfigureAwait(false);
            active = id;
            pinned = pin ? id : null;
            delays[id] = delay;
            Publish(pin ? "主线路已固定。" : "主线路已切换。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
        {
            Publish("线路验证或切换失败，保留当前主线路。");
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
            Send(new JsonObject
            {
                ["generation"] = generation,
                ["lineSession"] = "macos-phase1-" + generation,
                ["notice"] = notice,
                ["on"] = false,
                ["dead"] = core is null,
                ["system"] = false,
                ["tun"] = false,
                ["busy"] = importing,
                ["speedBusy"] = false,
                ["active"] = active,
                ["pinned"] = pinned,
                ["networkLabel"] = "本机代理",
                ["port"] = JsonNodes.Value(core?.ProxyPort),
                ["runtime"] = new JsonObject
                {
                    ["os"] = "HiProx Mac 开发版",
                    ["core"] = "HiProx Core 1.2.2",
                    ["web"] = "WKWebView"
                },
                ["ui"] = new JsonObject
                {
                    ["Theme"] = theme,
                    ["Language"] = language,
                    ["Layout"] = homeLayout,
                    ["Color"] = "#7652da",
                    ["Density"] = "standard"
                },
                ["settings"] = new JsonObject
                {
                    ["LineView"] = layout,
                    ["Parallel"] = 12,
                    ["TimeoutSeconds"] = 3,
                    ["Interval"] = 15,
                    ["Auto"] = true,
                    ["NotifyExit"] = true,
                    ["WarnUsage"] = true
                },
                ["strategy"] = new JsonObject { ["Mode"] = "manual", ["FailoverFailures"] = 3 },
                ["backups"] = new JsonArray(),
                ["areas"] = JsonNodes.FromStrings(["其他"]),
                ["sources"] = SourceRows(),
                ["lines"] = LineRows(),
                ["rules"] = new JsonArray(),
                ["log"] = new JsonArray(),
                ["remoteRuleSets"] = new JsonArray(),
                ["health"] = new JsonObject { ["results"] = new JsonArray(), ["history"] = new JsonArray(), ["interval"] = 0 },
                ["websites"] = new JsonObject { ["ready"] = false, ["interval"] = 0, ["sites"] = new JsonArray() },
                ["monitor"] = new JsonObject { ["available"] = false, ["rows"] = new JsonArray(), ["traffic"] = new JsonArray() },
                ["vault"] = new JsonObject { ["snapshots"] = new JsonArray() },
                ["speed"] = new JsonObject
                {
                    ["parallel"] = testing ? 1 : 0,
                    ["budgetMiB"] = 8,
                    ["maxSelection"] = int.MaxValue,
                    ["maxDownloadSelection"] = 0,
                    ["auto"] = new JsonObject(),
                    ["queue"] = Queue(state, speedStop)
                }
            });
        }
    }

    private JsonArray SourceRows()
    {
        var rows = new JsonArray();
        if (lines.Length != 0)
            rows.Add((JsonNode?)new JsonObject { ["name"] = "本地导入", ["remote"] = false, ["hours"] = 0 });
        return rows;
    }

    private JsonArray LineRows()
    {
        var rows = new JsonArray();
        foreach (var line in lines)
        {
            var measured = delays.TryGetValue(line.Id, out var delay);
            rows.Add((JsonNode?)new JsonObject
            {
                ["id"] = line.Id,
                ["key"] = line.Id,
                ["name"] = line.Name,
                ["type"] = line.Type,
                ["region"] = "其他",
                ["source"] = "本地导入",
                ["sourceIndex"] = 0,
                ["ms"] = delay ?? 0,
                ["ready"] = delay.HasValue,
                ["favorite"] = favorites.Contains(line.Id),
                ["age"] = 0,
                ["fail"] = measured && delay is null ? 1 : 0,
                ["bench"] = new JsonObject
                {
                    ["attempts"] = measured ? 1 : 0,
                    ["passed"] = delay.HasValue ? 1 : 0,
                    ["median"] = JsonNodes.Value(delay),
                    ["age"] = 0,
                    ["delayFailed"] = measured && delay is null,
                    ["history"] = new JsonArray()
                }
            });
        }
        return rows;
    }

    private static JsonNode? Queue(Batch? state, CancellationTokenSource? stop)
    {
        if (state is null) return null;
        var stages = new JsonObject();
        foreach (var pair in state.Stages) stages[pair.Key] = pair.Value;
        return new JsonObject
        {
            ["quick"] = true,
            ["running"] = stop is not null,
            ["cancelled"] = state.Cancelled,
            ["interrupted"] = state.Interrupted,
            ["cancelling"] = stop?.IsCancellationRequested ?? false,
            ["started"] = JsonValue.Create(state.Started),
            ["ended"] = JsonNodes.Value(state.Ended),
            ["total"] = state.Stages.Count,
            ["done"] = state.Results.Count,
            ["delayDone"] = state.Results.Count,
            ["failed"] = state.Results.Values.Count(result => result is null),
            ["capacity"] = 1,
            ["limit"] = 12,
            ["stages"] = stages
        };
    }

    private static JsonObject ResultRows(Batch last)
    {
        var rows = new JsonObject();
        foreach (var pair in last.Results)
            rows[pair.Key] = new JsonObject { ["ms"] = JsonNodes.Value(pair.Value), ["at"] = JsonValue.Create(last.Ended!.Value) };
        return rows;
    }

    private void Intake(JsonElement message, JsonObject data) =>
        Send(new JsonObject { ["kind"] = "intake", ["request"] = Int(message, "request"), ["data"] = data });

    private void Send(JsonNode message) { if (!disposed) Message?.Invoke(message.ToJsonString()); }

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
