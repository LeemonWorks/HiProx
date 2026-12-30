using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    public Func<HttpMessageHandler>? VaultTransport { get; init; }

    private async Task<string> VaultExportAsync(JsonElement message, bool local, CancellationToken token)
    {
        var password = VaultCodec.Password(message, true);
        string? path = null;
        if (local)
        {
            if (VaultFiles is not { } files) throw new VaultProblem("保险库文件接口未就绪");
            path = files.ChooseSave("HiProx-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".hiprox");
            if (path is null) throw new OperationCanceledException();
            if (!Path.GetExtension(path).Equals(".hiprox", StringComparison.OrdinalIgnoreCase))
                throw new VaultProblem("备份文件须使用 .hiprox 扩展名");
        }
        else
        {
            if (!Bool(message, "overwrite")) throw new VaultProblem("请先确认写入此地址，并替换已有的远端备份");
            if (!VaultOptions().WebDav) throw new VaultProblem("请先在保险库设置中启用 WebDAV");
        }
        token.ThrowIfCancellationRequested();
        await EnsureProfileKeychainAsync().ConfigureAwait(false);
        var profile = VaultCurrentProfile();
        var encrypted = await Task.Run(() =>
        {
            var body = VaultCodec.Serialize(ExportPortable(profile));
            try { return VaultCodec.Encrypt(body, password); }
            finally { CryptographicOperations.ZeroMemory(body); }
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (path is not null)
        {
            VaultFiles!.WriteFile(path, encrypted);
            return "已导出密码加密备份：" + path;
        }
        await VaultWebDavAsync(message, encrypted, token).ConfigureAwait(false);
        return "WebDAV 加密备份已上传";
    }

    private async Task<string> VaultImportAsync(JsonElement message, bool local, CancellationToken token)
    {
        if (local && Bool(message, "legacy")) throw new VaultProblem("旧版 Windows 账户备份无法在 Mac 上解密");
        var password = VaultCodec.Password(message, false);
        string? path = null;
        byte[] encrypted;
        if (local)
        {
            if (VaultFiles is not { } files) throw new VaultProblem("保险库文件接口未就绪");
            path = files.ChooseOpen("选择 HiProx 密码加密备份");
            if (path is null) throw new OperationCanceledException();
            encrypted = files.ReadFile(path);
        }
        else
        {
            if (!VaultOptions().WebDav) throw new VaultProblem("请先在保险库设置中启用 WebDAV");
            encrypted = await VaultWebDavAsync(message, null, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        var profile = await Task.Run(() =>
        {
            var body = VaultCodec.Decrypt(encrypted, password);
            try { return ImportPortable(VaultCodec.ReadProfile(body)); }
            finally { CryptographicOperations.ZeroMemory(body); }
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await EnsureProfileKeychainAsync().ConfigureAwait(false);
        vaultPreview = VaultPreviewOf(profile, path ?? "WebDAV 加密备份");
        return path is null ? "已校验备份，等待确认恢复" : "已校验备份，等待确认恢复：" + path;
    }

    // One explicit WebDAV exchange: HEAD for the current ETag, then a conditional PUT, or a bounded GET.
    private async Task<byte[]> VaultWebDavAsync(JsonElement message, byte[]? upload, CancellationToken token)
    {
        var address = VaultText(message, "address", 2048).Trim();
        var pathStart = address.IndexOf('/', Math.Min(address.Length, 8));
        if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            address.Any(character => char.IsControl(character) || character == '\\') || address.Contains('?') ||
            address.Contains('#') || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host.Length == 0 || uri.UserInfo != "" || uri.AbsolutePath.EndsWith('/') || pathStart < 0 ||
            address.AsSpan(8, pathStart - 8).Contains('@'))
            throw new VaultProblem("请输入不含凭据、查询或片段的 HTTPS 文件地址");
        var user = VaultText(message, "user", 256);
        var secret = VaultText(message, "webPassword", 1024);
        if (user.Contains(':') || user.Any(char.IsControl) || secret.Any(char.IsControl) || (user.Length == 0) != (secret.Length == 0))
            throw new VaultProblem("请提供有效的 WebDAV 用户名和密码，或将两者都留空");
        if (secret.Length != 0 && secret == VaultCodec.Text(message, "password", 256))
            throw new VaultProblem("备份密码必须与 WebDAV 登录密码不同");
        AuthenticationHeaderValue? authorization = null;
        if (user.Length != 0)
        {
            var credentials = Encoding.UTF8.GetBytes(user + ":" + secret);
            try { authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(credentials)); }
            finally { CryptographicOperations.ZeroMemory(credentials); }
        }
        using var client = new HttpClient(VaultTransport?.Invoke() ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, UseDefaultCredentials = false,
            CheckCertificateRevocationList = true
        }) { Timeout = Timeout.InfiniteTimeSpan };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var limited = deadline.Token;
        HttpRequestMessage Request(HttpMethod method)
        {
            var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = authorization;
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            return request;
        }
        void Check(HttpResponseMessage response)
        {
            var code = (int)response.StatusCode;
            if (code is >= 300 and < 400) throw new VaultProblem("WebDAV 返回重定向；请填写最终的 HTTPS 文件地址");
            if (code == 412) throw new VaultProblem("远端文件已变化，上传未覆盖，请重新操作");
            if (!response.IsSuccessStatusCode) throw new VaultProblem("WebDAV 请求失败 · HTTP " + code.ToString(CultureInfo.InvariantCulture));
        }
        if (upload is not null)
        {
            using var head = Request(HttpMethod.Head);
            using var info = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, limited).ConfigureAwait(false);
            using var put = Request(HttpMethod.Put);
            if (info.StatusCode == HttpStatusCode.NotFound) put.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
            else
            {
                Check(info);
                var tag = info.Headers.ETag;
                if (tag is null || tag.IsWeak || tag.Tag == "*")
                    throw new VaultProblem("服务器未提供强 ETag，无法安全覆盖远端文件");
                put.Headers.IfMatch.Add(tag);
            }
            put.Content = new ByteArrayContent(upload);
            put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var sent = await client.SendAsync(put, HttpCompletionOption.ResponseHeadersRead, limited).ConfigureAwait(false);
            Check(sent);
            if (sent.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent))
                throw new VaultProblem("服务器未确认完成写入，请检查远端文件");
            return [];
        }
        using var get = Request(HttpMethod.Get);
        using var response = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, limited).ConfigureAwait(false);
        Check(response);
        if (response.StatusCode != HttpStatusCode.OK) throw new VaultProblem("服务器未返回完整备份");
        if (response.Content.Headers.ContentLength > VaultCodec.FileLimit) throw new VaultProblem("远端备份超出大小限制");
        using var stream = await response.Content.ReadAsStreamAsync(limited).ConfigureAwait(false);
        using var content = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), limited).ConfigureAwait(false)) != 0)
        {
            if (content.Length + read > VaultCodec.FileLimit) throw new VaultProblem("远端备份超出大小限制");
            content.Write(buffer, 0, read);
        }
        return content.ToArray();
    }
}
