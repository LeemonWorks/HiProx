using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private int probeParallel = 12, probeTimeout = 3, probeInterval = 15;
    private bool connectOnStart, notifyExit = true, warnUsage = true;
    private JsonObject appearance = new() { ["Color"] = "#7652da", ["Density"] = "standard",
        ["Quota"] = 15, ["Days"] = 7, ["Shortcut"] = "k", ["TrayRate"] = true, ["History"] = 60, ["HideFull"] = true };
    private string scene = "standard";
    private string networkId = "", networkLabel = "未识别网络";
    private JsonObject networkScenes = new();
    public Func<bool>? LowPowerMode { get; init; }

    private void IdentifyNetwork()
    {
        if (!allowMaintenance) return;
        try
        {
            var network = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => item.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                    item.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Ethernet
                        or System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
                .Select(item => (item.Name, Gateway: item.GetIPProperties().GatewayAddresses.FirstOrDefault()?.Address,
                    Wireless: item.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211))
                .FirstOrDefault(item => item.Gateway is not null);
            if (network.Gateway is null) { networkId = ""; networkLabel = "未识别网络"; return; }
            networkLabel = network.Name;
            var basis = $"{network.Name}|{network.Gateway}";
            var ssid = network.Wireless ? WirelessNetwork?.Invoke(network.Name) : null;
            var previous = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)));
            networkId = string.IsNullOrEmpty(ssid) ? previous :
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis + "|" + ssid)));
            if (networkId != previous && networkScenes[networkId] == null && networkScenes[previous] != null)
            {
                networkScenes[networkId] = networkScenes[previous]!.DeepClone();
                networkScenes.Remove(previous);
            }
        }
        catch (Exception e) when (e is System.Net.NetworkInformation.NetworkInformationException or PlatformNotSupportedException)
        { networkId = ""; networkLabel = "未识别网络"; }
        finally { scene = networkScenes[networkId]?.GetValue<string>() ?? "standard"; }
    }
    internal Func<string, string?>? WirelessNetwork { get; init; }
    public Func<bool>? LoginEnabled { get; init; }
    public Action<bool>? SetLoginEnabled { get; init; }

    private JsonObject UiPreferences()
    {
        var result = appearance.DeepClone().AsObject();
        result["WebTimeout"] = siteTimeout;
        result["Theme"] = theme;
        result["Language"] = language;
        result["Layout"] = homeLayout;
        return result;
    }

    private JsonObject SavePreferences() => new()
    {
        ["appearance"] = appearance.DeepClone(), ["scene"] = scene, ["networks"] = networkScenes.DeepClone(),
        ["parallel"] = probeParallel, ["timeout"] = probeTimeout, ["interval"] = probeInterval,
        ["autoUpdates"] = automaticUpdates, ["connect"] = connectOnStart, ["notify"] = notifyExit, ["warn"] = warnUsage
    };

    private void RestorePreferences(JsonObject profile)
    {
        if (profile["preferences"] is not JsonObject saved) return;
        if (saved["appearance"] is JsonObject prefs)
            foreach (var option in prefs) appearance[option.Key] = option.Value?.DeepClone();
        exitBook.Limit = Math.Clamp(appearance["History"]!.GetValue<int>(), 1, 500);
        networkScenes = saved["networks"]?.DeepClone().AsObject() ?? new JsonObject();
        scene = saved["scene"]?.GetValue<string>() ?? "standard";
        probeParallel = Math.Clamp(saved["parallel"]?.GetValue<int>() ?? 12, 2, 24);
        probeTimeout = Math.Clamp(saved["timeout"]?.GetValue<int>() ?? 3, 2, 8);
        probeInterval = Math.Clamp(saved["interval"]?.GetValue<int>() ?? 15, 10, 60);
        automaticUpdates = saved["autoUpdates"]?.GetValue<bool>() ?? false;
        connectOnStart = saved["connect"]?.GetValue<bool>() ?? false;
        notifyExit = saved["notify"]?.GetValue<bool>() ?? true;
        warnUsage = saved["warn"]?.GetValue<bool>() ?? true;
    }

    private void SaveDesktop(JsonElement message)
    {
        if (!message.TryGetProperty("ui", out var ui) || ui.ValueKind != JsonValueKind.Object) return;
        var updated = sources.ToArray();
        if (message.TryGetProperty("hours", out var hours))
        {
            if (hours.ValueKind != JsonValueKind.Array || hours.GetArrayLength() != sources.Length)
            { Publish("订阅已变化，请重试。"); return; }
            for (var index = 0; index < updated.Length; index++)
            {
                if (hours[index].ValueKind != JsonValueKind.Number || !hours[index].TryGetInt32(out var value) || value is < 0 or > 720)
                { Publish("更新周期应在 0 到 720 小时之间。"); return; }
                updated[index] = updated[index] with { Hours = value };
            }
        }
        foreach (var (field, min, max) in new[] { ("Quota", 0, 100), ("Days", 0, 365), ("History", 1, 500) })
            if (ui.TryGetProperty(field, out _) && (Int(ui, field) < min || Int(ui, field) > max))
            { Publish("请检查流量、到期或历史条数设置。"); return; }
        VaultSnapshotBeforeChange("settings");
        var previous = (theme, language, homeLayout, scene, sources, appearance, networkScenes, exitBook.Limit);
        appearance = appearance.DeepClone().AsObject();
        networkScenes = networkScenes.DeepClone().AsObject();
        if (String(ui, "Theme") is "system" or "light" or "dark") theme = String(ui, "Theme")!;
        if (String(ui, "Language") is "zh" or "tw" or "en") language = String(ui, "Language")!;
        if (String(ui, "Layout") is { Length: <= 140 } requested)
            homeLayout = string.Join(' ', requested.Split(' ').Where(HomeWidgets.Contains).Distinct());
        if (String(ui, "Color") is { } color && Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$")) appearance["Color"] = color;
        if (String(ui, "Density") is "standard" or "compact" or "room") appearance["Density"] = String(ui, "Density");
        if (String(ui, "Shortcut") is { Length: 1 } shortcut && char.IsAsciiLetter(shortcut[0])) appearance["Shortcut"] = shortcut;
        foreach (var field in new[] { "Mini", "HideFull", "Private", "TrayRate", "Narrow", "LayoutChosen" })
            if (ui.TryGetProperty(field, out _)) appearance[field] = Bool(ui, field);
        foreach (var field in new[] { "Quota", "Days", "History" })
            if (ui.TryGetProperty(field, out _)) appearance[field] = Int(ui, field);
        exitBook.Limit = appearance["History"]!.GetValue<int>();
        if (String(message, "scene") is "standard" or "pause" or "metered")
        {
            scene = String(message, "scene")!;
            if (scene == "standard") networkScenes.Remove(networkId);
            else if (networkId != "")
            {
                if (networkScenes.Count >= 128 && !networkScenes.ContainsKey(networkId))
                    networkScenes.Remove(networkScenes.First().Key);
                networkScenes[networkId] = scene;
            }
        }
        sources = updated;
        try { lock (sync) SaveProfile(sources, lines, active, pinned); }
        catch (Exception error) when (IsProfileError(error))
        {
            (theme, language, homeLayout, scene, sources, appearance, networkScenes, exitBook.Limit) = previous;
            Publish("外观和计划未能保存，已恢复此前设置。");
            return;
        }
        if (scene != "standard" && batch?.Automatic == true) CancelSpeed();
        pending = null;
        nextSourceAttempt.Clear();
        Publish();
    }
}
