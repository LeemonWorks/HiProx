using AppKit;
using CoreGraphics;
using Foundation;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

internal sealed partial class MacDesktop
{
    private NSObject? wakeObserver;
    private CancellationTokenSource? resumeDelay;
    private NSPanel? mini;
    private NSButton? miniButton;
    private int displayedGeneration;
    private NSMenuItem? proxyMenu;
    private NSMenu? routeMenu;
    private string? listedRoute;
    private int listedGeneration;

    private void SendMenu(string operation, string? id = null)
    {
        if (session is null || terminating) return;
        Receive(new JsonObject { ["op"] = operation, ["id"] = id, ["generation"] = displayedGeneration }.ToJsonString());
    }
    private const string Project = "https://github.com/LeemonWorks/HiProx";
    private static readonly string[] Documents = ["CHANGELOG.md", "LICENSE", "THIRD_PARTY_NOTICES.md", "PRIVACY.md", "TRADEMARK.md"];

    private void OnAddressChanged(object? sender, EventArgs args) => BeginInvokeOnMainThread(ResumeNetwork);

    private async void ResumeNetwork()
    {
        if (terminating || session is null) return;
        resumeDelay?.Cancel();
        using var delay = new CancellationTokenSource();
        resumeDelay = delay;
        try
        {
            await Task.Delay(1800, delay.Token);
            if (!terminating) await session.NetworkChangedAsync(delay.Token);
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally { if (resumeDelay == delay) resumeDelay = null; }
    }

    private void UpdateDesktopStatus(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var state = doc.RootElement;
        if (!state.TryGetProperty("ui", out var ui)) return;
        displayedGeneration = state.GetProperty("generation").GetInt32();
        var enabled = state.GetProperty("on").GetBoolean();
        var label = state.GetProperty("tun").GetBoolean() ? "TUN" : enabled ? "系统代理" : "未接管";
        bool Flag(string key) => ui.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.True;
        var selected = state.GetProperty("active").GetString();
        if (proxyMenu is not null) proxyMenu.Title = state.GetProperty("system").GetBoolean() ? "关闭系统代理" : "开启系统代理";
        if (state.TryGetProperty("lines", out var rows) && routeMenu is not null &&
            (listedGeneration != displayedGeneration || listedRoute != selected))
        {
            listedGeneration = displayedGeneration;
            listedRoute = selected;
            routeMenu.RemoveAllItems();
            routeMenu.AddItem(new NSMenuItem("恢复自动选线", (_, _) => SendMenu("auto")));
            foreach (var row in rows.EnumerateArray().Where(item => !item.GetProperty("excluded").GetBoolean()).Take(30))
            {
                var key = row.GetProperty("id").GetString();
                var name = row.GetProperty("name").GetString();
                var title = key == selected ? "✓ " + name : name;
                routeMenu.AddItem(new NSMenuItem(title ?? "", (_, _) =>
                {
                    if (listedGeneration == displayedGeneration) SendMenu("manual", key);
                    else Open();
                }));
            }
        }
        if (!Flag("Private") && state.TryGetProperty("lineName", out var shortName) && shortName.GetString() is { } shortLabel)
            label += " · " + shortLabel;
        else if (!Flag("Private") && selected is { } id && rows.ValueKind == JsonValueKind.Array)
            foreach (var line in rows.EnumerateArray())
                if (line.GetProperty("id").GetString() == id)
                {
                    label += " · " + line.GetProperty("name").GetString();
                    break;
                }
        if (enabled && Flag("TrayRate"))
            label += $"  ↓ {state.GetProperty("down").GetString()}  ↑ {state.GetProperty("up").GetString()}";
        if (status?.Button is { } button) button.ToolTip = label;
        if (!Flag("Mini") || Flag("HideFull") && window?.StyleMask.HasFlag(NSWindowStyle.FullScreenWindow) == true)
        {
            mini?.OrderOut(this);
            return;
        }
        if (mini is null)
        {
            mini = new NSPanel(new CGRect(80, 120, 250, 42), NSWindowStyle.Titled | NSWindowStyle.Utility,
                NSBackingStore.Buffered, false) { Title = "HiProx", FloatingPanel = true, HidesOnDeactivate = false };
            miniButton = new NSButton(new CGRect(6, 5, 238, 32));
            miniButton.Activated += (_, _) => Open();
            mini.ContentView!.AddSubview(miniButton);
        }
        miniButton!.Title = label;
        mini.OrderFrontRegardless();
    }

    private bool HandleHostCommand(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var request = doc.RootElement;
        if (!request.TryGetProperty("op", out var operation)) return false;
        var op = operation.GetString();
        if (op is not ("notice" or "aboutLink" or "supportOpen" or "supportCopy" or "appUpdateManual")) return false;
        if (!request.TryGetProperty("generation", out var generation) || generation.GetInt32() != displayedGeneration) return true;
        var key = request.TryGetProperty("key", out var value) ? value.GetString() : null;
        if (op == "notice")
        {
            var file = Documents.FirstOrDefault(name => "notice." + name == key);
            if (file is null) return true;
            var names = new JsonArray();
            foreach (var name in Documents) names.Add((JsonNode?)JsonValue.Create("notice." + name));
            Deliver(new JsonObject { ["kind"] = "notice", ["key"] = key, ["names"] = names,
                ["text"] = File.ReadAllText(Path.Combine(NSBundle.MainBundle.ResourcePath!, file)) }.ToJsonString());
            return true;
        }
        var url = op switch
        {
            "supportOpen" or "supportCopy" => DesktopSession.SupportAddress,
            "appUpdateManual" => Project + "/releases/latest",
            _ => key switch { "project" => Project, "issue" => Project + "/issues",
                "db" => "https://db-ip.com/db/download/ip-to-country-lite", _ => null }
        };
        if (url is null) return true;
        if (op is "aboutLink" or "supportCopy") CopyToPasteboard(url);
        else NSWorkspace.SharedWorkspace.OpenUrl(new NSUrl(url));
        return true;
    }
}
