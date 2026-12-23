using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private bool automaticUpdates, updateFailed;
    private string? availableVersion, updateNotes;
    private string updateStatus = "检查 GitHub 正式版中的 Mac 安装包。";
    private DateTime nextUpdate;

    private async Task CheckMacUpdateAsync(bool manual, CancellationToken token)
    {
        if (manual && availableVersion is not null)
        {
            Send(new JsonObject { ["kind"] = "macRelease" });
            return;
        }
        nextUpdate = DateTime.UtcNow.AddHours(1);
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx-Mac/5.1.2");
        try
        {
            using var doc = JsonDocument.Parse(await client.GetStringAsync(
                "https://api.github.com/repos/LeemonWorks/HiProx/releases/latest", token).ConfigureAwait(false));
            var release = doc.RootElement;
            var tag = String(release, "tag_name")?.TrimStart('v');
            if (!Version.TryParse(tag, out var version)) throw new InvalidDataException();
            var suffix = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-arm64.dmg" : "-x64.dmg";
            var match = release.GetProperty("assets").EnumerateArray().Any(asset =>
                String(asset, "name") is { } name && name.StartsWith("HiProx-macOS-", StringComparison.Ordinal) &&
                name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            availableVersion = match && version > new Version(5, 1, 2) ? tag : null;
            updateNotes = availableVersion is null ? null : String(release, "body");
            updateFailed = false;
            updateStatus = !match ? "该正式发布尚无适用于这台 Mac 的 DMG。" :
                availableVersion is null ? "当前已是最新版本。" : "有可用更新，可打开 GitHub 下载对应的 DMG。";
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or OperationCanceledException or
            InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            updateFailed = true;
            updateStatus = "未能检查 Mac 更新，请稍后重试。";
        }
        Publish();
    }
}
