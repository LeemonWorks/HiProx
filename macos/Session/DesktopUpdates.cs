using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    internal const string MacVersion = "5.1.2";
    internal const int MacBuild = 7;
    internal sealed record MacPackage(Version Version, int Build, string Name, string Url, long Size, string Hash, string? Notes);
    internal Func<HttpMessageHandler>? UpdateTransport { get; init; }
    internal Func<string, MacPackage, Task>? PrepareUpdate { get; init; }
    internal Action<string>? OpenOnExit { get; init; }
    private bool automaticUpdates, updateFailed;
    private string? availableVersion, updateNotes, updatePath, offerToken;
    private string updateStatus = "检查 GitHub 正式版中的 Mac 安装包。";
    private DateTime nextUpdate;
    private MacPackage? package;
    private CancellationTokenSource? updateStop;
    private Task? updateJob;

    internal static MacPackage? FindUpdate(JsonElement releases, string arch)
    {
        MacPackage? best = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (Bool(release, "draft") || Bool(release, "prerelease")) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = String(asset, "name") ?? "";
                var match = Regex.Match(name, @"\AHiProx-macOS-(\d+\.\d+\.\d+)-build([1-9]\d*)-(arm64|x64)\.dmg\z");
                if (!match.Success || match.Groups[3].Value != arch ||
                    !Version.TryParse(match.Groups[1].Value, out var version) ||
                    !int.TryParse(match.Groups[2].Value, out var build)) continue;
                var current = Version.Parse(MacVersion);
                if (version < current || version == current && build <= MacBuild ||
                    best != null && (best.Version > version || best.Version == version && best.Build >= build)) continue;
                var tag = String(release, "tag_name");
                if (tag is null || !Regex.IsMatch(tag, @"\A[A-Za-z0-9._-]+\z")) continue;
                var url = $"https://github.com/LeemonWorks/HiProx/releases/download/{tag}/{name}";
                if (String(asset, "browser_download_url") != url) continue;
                var digest = String(asset, "digest") ?? "";
                if (!Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z") ||
                    !asset.GetProperty("size").TryGetInt64(out var size) || size is <= 0 or > 1073741824)
                    throw new InvalidDataException("发布包缺少有效的 SHA-256 或大小信息。");
                best = new(version, build, name, url, size, digest[7..], String(release, "body"));
            }
        }
        return best;
    }

    private Task CheckMacUpdateAsync(bool manual, CancellationToken token)
    {
        if (updateStop != null) return Task.CompletedTask;
        if (!manual && updatePath != null) { nextUpdate = DateTime.UtcNow.AddHours(1); return Task.CompletedTask; }
        if (manual && updatePath != null) { OfferUpdate(); return Task.CompletedTask; }
        nextUpdate = DateTime.UtcNow.AddHours(1);
        var download = manual ? package : null;
        updateStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        updateFailed = false;
        updateStatus = download == null ? "正在检查 Mac 更新…" : "正在下载 0%";
        Publish();
        updateJob = RunUpdateAsync(download, updateStop);
        return Task.CompletedTask;
    }

    private async Task RunUpdateAsync(MacPackage? download, CancellationTokenSource stop)
    {
        using var client = new HttpClient(UpdateTransport?.Invoke() ?? new HttpClientHandler { UseCookies = false })
            { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HiProx-Mac/" + MacVersion);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        deadline.CancelAfter(download == null ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(30));
        var token = deadline.Token;
        string? path = null, error = null;
        MacPackage? found = null;
        try
        {
            if (download == null)
            {
                using var releases = JsonDocument.Parse(await client.GetStringAsync(
                    "https://api.github.com/repos/LeemonWorks/HiProx/releases?per_page=100", token).ConfigureAwait(false));
                found = FindUpdate(releases.RootElement, RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64");
            }
            else
            {
                using var response = await client.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var dir = Directory.CreateTempSubdirectory("HiProx-");
                path = Path.Combine(dir.FullName, download.Name);
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[131072];
                int count, last = 0;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                {
                    if (file.Position + count > download.Size) throw new InvalidDataException("下载长度超出发布大小。");
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    int percent = (int)(file.Position * 100 / download.Size);
                    if (percent != last && await commands.WaitAsync(0, token).ConfigureAwait(false))
                    {
                        try { last = percent; updateStatus = $"正在下载 {percent}%"; Publish(); }
                        finally { commands.Release(); }
                    }
                }
                if (file.Position != download.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(download.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新包大小或 SHA-256 校验失败。");
            }
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        { error = "GitHub 限流或拒绝访问，请稍后重试或手动下载。"; }
        catch (OperationCanceledException) { error = stop.IsCancellationRequested ? "已取消更新。" : "更新超时，请重试。"; }
        catch (Exception e) when (e is IOException or HttpRequestException or UnauthorizedAccessException or JsonException or
            InvalidDataException or InvalidOperationException or KeyNotFoundException)
        { error = "更新失败，请重试。" + e.Message; }
        try
        {
            await commands.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                updateStop = null;
                if (stop.IsCancellationRequested) error = "已取消更新。";
                updateFailed = error != null && !stop.IsCancellationRequested;
                if (error != null) updateStatus = error;
                else if (download != null)
                {
                    updatePath = path;
                    path = null;
                    updateStatus = "下载校验通过，请确认更新。";
                }
                else if (updatePath == null)
                {
                    package = found;
                    availableVersion = found == null ? null : $"{found.Version} Build {found.Build}";
                    updateNotes = found?.Notes;
                    updateStatus = found == null ? "未发现适用于此架构的更新。" : "发现新版本，可下载对应架构的 DMG。";
                }
                Publish();
                if (download != null && updatePath != null) OfferUpdate();
            }
            finally { commands.Release(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            stop.Dispose();
            if (path != null) RemoveDownload(path);
        }
    }

    private static void RemoveDownload(string path)
    {
        try { File.Delete(path); Directory.Delete(Path.GetDirectoryName(path)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine(e); }
    }

    private void OfferUpdate()
    {
        offerToken = Guid.NewGuid().ToString("N");
        Send(new JsonObject { ["kind"] = "appUpdateOffer", ["version"] = availableVersion,
            ["current"] = $"{MacVersion} Build {MacBuild}", ["token"] = offerToken,
            ["notes"] = updateNotes, ["path"] = package!.Url, ["hash"] = package.Hash });
    }

    private async Task InstallUpdateAsync(JsonElement request)
    {
        if (offerToken == null || offerToken != String(request, "token") || package == null || updatePath == null ||
            PrepareUpdate == null || OpenOnExit == null) return;
        offerToken = null;
        try
        {
            if (profileBlocked) throw new IOException("无法读取当前配置。");
            await using (var file = File.OpenRead(updatePath))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(package.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包已变化，请重新下载。");
            await PrepareUpdate(updatePath, package).ConfigureAwait(false);
            VaultStore().Save(VaultCurrentProfile(), "manual");
            OpenOnExit(updatePath);
            updatePath = null;
        }
        catch (Exception e) when (IsVaultError(e) || e is VaultProblem or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            RemoveDownload(updatePath!);
            updatePath = null;
            updateFailed = true;
            updateStatus = "更新准备失败，未退出。" + e.Message;
            Publish();
        }
    }
}
