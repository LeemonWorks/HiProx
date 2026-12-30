using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    internal const string MacVersion = "5.1.3";
    internal const int MacBuild = 10;
    internal sealed record MacPackage(Version Version, int Build, string Name, string Url, long Size, string Hash, string? Notes);
    internal Func<HttpMessageHandler>? UpdateTransport { get; init; }
    internal Func<string, MacPackage, Task>? PrepareUpdate { get; init; }
    internal Action<string>? OpenOnExit { get; init; }
    internal string UpdateArchitecture { get; init; } = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    internal event Action<string>? DesktopNotice;
    internal Action<MacPackage>? RememberUpdate { get; init; }
    internal string? PreviousUpdate { get; init; }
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
                var embedded = Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z");
                var checksum = !embedded && digest.Length == 0 && release.GetProperty("assets").EnumerateArray().Any(a =>
                    String(a, "name") == name + ".sha256" && String(a, "browser_download_url") == url + ".sha256" &&
                    Int(a, "size") is > 0 and <= 4096);
                if (!embedded && !checksum || !asset.GetProperty("size").TryGetInt64(out var size) || size is <= 0 or > 1073741824)
                    throw new InvalidDataException("发布包缺少有效的 SHA-256 或大小信息。");
                best = new(version, build, name, url, size, embedded ? digest[7..] : "", String(release, "body"));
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
                const string api = "https://api.github.com/repos/LeemonWorks/HiProx/releases";
                for (int page = 1; ; page++)
                {
                    HttpResponseMessage response;
                    try
                    {
                        response = await client.GetAsync($"{api}?per_page=100&page={page}", token).ConfigureAwait(false);
                        if ((int)response.StatusCode >= 500) { response.Dispose(); throw new HttpRequestException("发布列表不可用"); }
                    }
                    catch (HttpRequestException) when (page == 1)
                    {
                        var latest = await client.GetStringAsync(api + "/latest", token).ConfigureAwait(false);
                        using var single = JsonDocument.Parse("[" + latest + "]");
                        found = FindUpdate(single.RootElement, UpdateArchitecture);
                        if (found == null) throw new InvalidDataException("发布列表暂不可用，最新发布未找到匹配更新。");
                        break;
                    }
                    using var pageResponse = response;
                    response.EnsureSuccessStatusCode();
                    using var releases = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                    var candidate = FindUpdate(releases.RootElement, UpdateArchitecture);
                    if (candidate != null && (found == null || candidate.Version > found.Version ||
                        candidate.Version == found.Version && candidate.Build > found.Build)) found = candidate;
                    if (!response.Headers.TryGetValues("Link", out var links) || !links.Any(v => v.Contains("rel=\"next\""))) break;
                }
                if (found is { Hash.Length: 0 })
                {
                    using var check = await client.GetAsync(found.Url + ".sha256", HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    check.EnsureSuccessStatusCode();
                    await check.Content.LoadIntoBufferAsync(4096).WaitAsync(token).ConfigureAwait(false);
                    var fields = (await check.Content.ReadAsStringAsync(token).ConfigureAwait(false)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length != 2 || fields[1].TrimStart('*') != found.Name || !Regex.IsMatch(fields[0], "^[a-fA-F0-9]{64}$"))
                        throw new InvalidDataException("发布摘要文件名或格式错误。");
                    found = found with { Hash = fields[0] };
                }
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
                if (error != null) { updateStatus = error; if (updateFailed) nextUpdate = DateTime.UtcNow.AddMinutes(15); }
                else if (download != null)
                {
                    updatePath = path;
                    path = null;
                    updateStatus = "下载校验通过，请确认更新。";
                }
                else if (updatePath == null)
                {
                    if (found != null && package?.Name != found.Name)
                        DesktopNotice?.Invoke($"发现 HiProx {found.Version} Build {found.Build}，可在关于与更新中下载。");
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
            VaultStore().Save(VaultCurrentProfile(), "update");
            if (!VaultStore().Prune(VaultOptions().Keep)) Publish("部分旧快照未能清理。");
            RememberUpdate?.Invoke(package);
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
