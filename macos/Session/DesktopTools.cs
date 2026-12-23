using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private string toolsResult = "";

    private async Task SetRuntimePortAsync(int port)
    {
        if (core is not { } current) return;
        var previous = current.ProxyPort;
        var selection = routePaused ? "REJECT" : active;
        await current.ChangePortAsync(port, selection, lifetime.Token).ConfigureAwait(false);
        try
        {
            if (ownedSystemProxy && systemProxy is not null)
                await systemProxy.SetAsync(current.ProxyPort).ConfigureAwait(false);
        }
        catch
        {
            await current.ChangePortAsync(previous, selection, lifetime.Token).ConfigureAwait(false);
            throw;
        }
    }

    private async Task LocalPortAsync(string op, JsonElement message)
    {
        string? problem = null;
        var port = Int(message, "port");
        var configured = StrategyNumber("Port");
        var before = core?.ProxyPort;
        try
        {
            if (op == "localPortCopy")
            {
                var scheme = String(message, "scheme");
                if (scheme is not ("socks5" or "http") || before is null) throw new InvalidDataException("代理未启动。");
                CopyRequested?.Invoke($"{scheme}://127.0.0.1:{before}");
            }
            else
            {
                if (port != 0 && port is < 1024 or > 65535) throw new InvalidDataException("端口范围为 1024–65535。");
                if (port != 0 && port != before)
                {
                    var pair = CoreProcess.ReserveMixedPort(port);
                    pair.Tcp.Dispose();
                    pair.Udp.Dispose();
                }
                if (op == "localPortSave" && (configured != port || port != 0 && before != port))
                {
                    if (siteStop is not null || speedStop is not null) throw new InvalidDataException("请先结束测速或站点检测。");
                    VaultSnapshotBeforeChange("settings");
                    await SetRuntimePortAsync(port).ConfigureAwait(false);
                    strategy["Port"] = port;
                    try { SaveProfile(sources, lines, active, pinned); }
                    catch
                    {
                        strategy["Port"] = configured;
                        if (before is not null) await SetRuntimePortAsync(before.Value).ConfigureAwait(false);
                        throw;
                    }
                    Publish();
                }
            }
        }
        catch (Exception e) when (IsProfileError(e) || e is SocketException or HttpRequestException or OperationCanceledException)
        { problem = e is InvalidDataException ? e.Message : "代理端口未能应用，请检查占用和授权。"; }
        Send(new JsonObject { ["kind"] = "localPortReply", ["request"] = Int(message, "request"),
            ["configured"] = StrategyNumber("Port"), ["port"] = JsonNodes.Value(core?.ProxyPort), ["error"] = problem });
    }

    private async Task NetworkToolsAsync(string op, JsonElement message)
    {
        if (op == "exportReport")
        {
            if (VaultFiles is not { } files) return;
            var path = files.ChooseSave($"HiProx-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            if (path is not null)
            {
                files.WriteFile(path, Encoding.UTF8.GetBytes($"HiProx 5.1.2 · {DateTime.Now}\n{toolsResult}\n系统代理 {ownedSystemProxy} · TUN {core?.TunActive == true}"));
                Publish("已导出网络诊断报告。");
            }
            return;
        }
        if (op == "repairNetwork")
        {
            if (siteStop is not null || speedStop is not null) { Publish("请先结束测速或站点检测。"); return; }
            if (core?.TunActive == true) await ToggleTunAsync(false).ConfigureAwait(false);
            if (core?.TunActive == true) return;
            var before = strategy.DeepClone().AsObject();
            var enabled = smartDns;
            try
            {
                VaultSnapshotBeforeChange("settings");
                strategy["Dns"] = strategy["NodeDns"] = "";
                smartDns = false;
                if (core is not null) await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token);
                SaveProfile(sources, lines, active, pinned);
                dnsVerified = false;
                Publish("已恢复默认解析设置。");
            }
            catch (Exception e) when (IsProfileError(e) || e is HttpRequestException or OperationCanceledException)
            {
                strategy = before;
                smartDns = enabled;
                if (core is not null) await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token);
                Publish("恢复网络设置失败。");
            }
            return;
        }
        var host = String(message, "host")?.Trim() ?? "";
        if (!ValidSiteHost(host)) { Publish("请输入有效域名。"); return; }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        var report = new List<string> { host };
        IPAddress[] addresses = [];
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            report.Add("系统 DNS · " + string.Join(", ", addresses.Take(6)));
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { report.Add("系统 DNS 查询失败"); }
        foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            var label = family == AddressFamily.InterNetwork ? "IPv4" : "IPv6";
            var ip = addresses.FirstOrDefault(address => address.AddressFamily == family);
            if (ip is null) { report.Add(label + " · 无地址"); continue; }
            try
            {
                using var tcp = new TcpClient(family);
                var watch = Stopwatch.StartNew();
                await tcp.ConnectAsync(ip, 443, token).ConfigureAwait(false);
                using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, token).ConfigureAwait(false);
                report.Add($"{label} · {watch.ElapsedMilliseconds} ms · {tls.SslProtocol} · 有效至 {tls.RemoteCertificate?.GetExpirationDateString()}");
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            { report.Add(label + " · TLS 检测失败或超时"); }
        }
        if (core is not null && !token.IsCancellationRequested)
        {
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy($"http://127.0.0.1:{core.ProxyPort}"),
                AllowAutoRedirect = false, UseCookies = false });
            try { report.Add("代理 HTTP · " + (await SiteRequestAsync(http, host, token).ConfigureAwait(false))["State"]); }
            catch (OperationCanceledException) { report.Add("代理 HTTP · 超时"); }
        }
        toolsResult = string.Join(Environment.NewLine, report);
        Publish();
    }
}
