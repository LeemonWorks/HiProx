using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession : IAsyncDisposable
{
    private static readonly HashSet<string> HomeWidgets = new(StringComparer.Ordinal)
    {
        "route", "sites", "mode", "health", "traffic", "events", "usage", "apps"
    };
    private sealed record Line(string Id, string Name, string Type, Dictionary<string, object> Config, string SourceKey);
    private readonly string executable;
    private readonly Uri target;
    private readonly Uri? downloadFixture;
    private readonly IProfileStore? profileStore;
    private readonly Func<int, HttpMessageHandler>? subscriptionTransport;
    private readonly SemaphoreSlim commands = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly object sync = new();
    private CoreProcess? core;
    private Line[] lines = [];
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
    public event Action<string>? CopyRequested;
    public int? CoreProcessId { get { lock (sync) return core?.ProcessId; } }

    public DesktopSession(string executable, Uri? target = null, IProfileStore? profileStore = null,
        Func<int, HttpMessageHandler>? subscriptionTransport = null, Uri? downloadFixture = null)
    {
        this.executable = executable;
        this.profileStore = profileStore;
        this.subscriptionTransport = subscriptionTransport;
        this.downloadFixture = downloadFixture;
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
            var op = String(message, "op");
            if (op is not ("ready" or "forgetImport" or "removeAnswer") && Int(message, "generation") != generation) return;

            switch (op)
            {
                case "ready":
                    await RestoreProfileAsync().ConfigureAwait(false);
                    break;
                case "previewImport":
                    await PreviewAsync(message).ConfigureAwait(false);
                    break;
                case "commitImport":
                    await CommitAsync(message).ConfigureAwait(false);
                    break;
                case "forgetImport":
                    pending = null;
                    break;
                case "update":
                case "updateOne":
                    await PreviewUpdateAsync(message, op == "updateOne").ConfigureAwait(false);
                    break;
                case "subscriptionRequest":
                case "saveSubscriptionRequest":
                    SubscriptionSettings(message, op == "saveSubscriptionRequest");
                    break;
                case "remark":
                    ChangeSourceRemark(message);
                    break;
                case "share":
                    ShareSubscription(message);
                    break;
                case "remove":
                    OfferRemoval(message);
                    break;
                case "removeAnswer":
                    await ConfirmRemovalAsync(message).ConfigureAwait(false);
                    break;
                case "compact":
                    var view = String(message, "view");
                    if (view is "list" or "dense" or "cards") layout = view;
                    SaveAndPublish();
                    break;
                case "desktop":
                    if (message.TryGetProperty("ui", out var ui) && ui.ValueKind == JsonValueKind.Object)
                    {
                        if (String(ui, "Theme") is "system" or "light" or "dark") theme = String(ui, "Theme")!;
                        if (String(ui, "Language") is "zh" or "tw" or "en") language = String(ui, "Language")!;
                        if (String(ui, "Layout") is { Length: <= 140 } requested)
                            homeLayout = string.Join(' ', requested.Split(' ').Where(HomeWidgets.Contains).Distinct());
                    }
                    SaveAndPublish();
                    break;
                case "manual":
                case "pin":
                    await SwitchAsync(String(message, "id"), String(message, "op") == "pin").ConfigureAwait(false);
                    break;
                case "auto":
                    pinned = null;
                    SaveAndPublish("已解除主线固定，当前仍为手动切换。");
                    break;
                case "favorite":
                    lock (sync)
                    {
                        var id = String(message, "id");
                        if (id is not null && lines.Any(line => line.Id == id))
                        {
                            if (!favorites.Add(id)) favorites.Remove(id);
                        }
                        SaveAndPublish();
                    }
                    break;
                case "rescan":
                case "speedQueue":
                case "benchmark":
                    if (op == "benchmark" && String(message, "mode") == "cancel") CancelSpeed();
                    else StartSpeed(message, op);
                    break;
                case "speedCancel":
                    CancelSpeed();
                    break;
                case "speedResults":
                    SendResults();
                    break;
                case "speedHistory":
                    SendHistory(message);
                    break;
                case "speedBudget":
                    UpdateSpeedBudget(message);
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
            SaveAndPublish(pin ? "主线路已固定。" : "主线路已切换。");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
        {
            Publish("线路验证或切换失败，保留当前主线路。");
        }
    }

    private void Publish(string? notice = null)
    {
        lock (sync)
        {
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
                    ["Auto"] = false,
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
                ["speed"] = SpeedState()
            });
        }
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
