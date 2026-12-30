using System.Net.Security;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private async Task NetworkAuditAsync()
    {
        var e = core;
        static async Task<IPAddress[]> CoreAnswers(CoreProcess current, string host, CancellationToken token) => Answers(await QueryDnsAsync(current, host, null, token));
        var result = new List<string>{DateTime.Now.ToString("HH:mm:ss")+" · "+networkLabel,
    System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()?"本机有活动网络接口":"网络已断开，请先检查网卡",
    e==null||e.Dead?"内核未运行，跳过代理对照":$"内核已运行 · {e.ProxyPort} · "+(e.TunActive?"TUN":ownedSystemProxy?"系统代理":"未接管")};
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        limit.CancelAfter(18000);
        async Task<string?> Resolver(string name, Func<Task<IPAddress[]>> lookup)
        {
            try
            {
                var ips = (await lookup().WaitAsync(limit.Token)).Where(DnsProbe.Public).ToArray();
                result.Add(name + " · " + (ips.Length == 0 ? "无可比公网地址" : string.Join(" / ", ips.Select(x => x.ToString()))));
                return ips.FirstOrDefault()?.ToString();
            }
            catch (Exception error) { result.Add(name + " · 未取得结果 " + error.GetType().Name); return null; }
        }
        if (e?.TunSocket != null && !e.TunActive) result.Add("TUN 未开启但同名网卡仍活动，请检查是否有其他 HiProx 实例");
        if (e == null || e.Dead)
        {
            try { var pair = CoreProcess.ReserveMixedPort(StrategyNumber("Port")); pair.Tcp.Dispose(); pair.Udp.Dispose(); }
            catch (IOException ex) { result.Add(ex.Message); }
        }
        else if (smartDns && dnsPicks.Length == 3)
        {
            try { if (!DnsAnswered(await QueryDnsAsync(e, DnsProbe.Hosts[2], "node", limit.Token))) throw new IOException(); result.Add("节点 DNS · 测试域名可解析"); }
            catch (Exception error) when (error is IOException or HttpRequestException) { result.Add("节点 DNS · 复核未通过，建议修复连接后复测"); }
        }
        const string host = "whoami.akamai.net";
        var sys = await Resolver("系统递归出口", () => Dns.GetHostAddressesAsync(host, limit.Token));
        if (e is { Dead: false })
        {
            var resolved = await Resolver("内核递归出口", () => CoreAnswers(e, host, limit.Token));
            var desired = smartDns ? dnsPicks.ElementAtOrDefault(1) : StrategyDns("Dns").FirstOrDefault();
            var target = desired == null ? null : await Resolver("首选递归出口", async () => new[] { await DnsProbe.Resolve(desired, host, limit.Token) });
            result.Add(resolved == null || target == null || sys == null ? "DNS 泄露风险 · 对照不足，检查是否启用内核 DNS 或 TUN" :
             resolved == target && sys != resolved ? "DNS 泄露风险 · 系统与内核出口不同，应用自行解析可能绕行" :
             resolved == sys && resolved != target ? "DNS 泄露风险 · 内核与系统一致，偏离首选。检查分流和运营商转发" :
             resolved == target ? "本轮出口一致，仍无法覆盖浏览器自带 DoH" : "出口存在差异，可能为递归集群轮换，建议复测");
            using var http = new HttpClient(new HttpClientHandler { Proxy = new WebProxy("http://127.0.0.1:" + e.ProxyPort), AllowAutoRedirect = false, UseCookies = false });
            foreach (string h in DnsProbe.Hosts.Take(2))
            {
                var r = await SiteRequestAsync(http, h, limit.Token);
                result.Add(h + " · 混合端口 " + r["State"]?.ToString());
            }
        }
        var tests = dnsReadings.Where(x => x.Error == "").ToArray();
        if (tests.Length > 0)
        {
            double dns = tests.Average(x => x.Ms), tls = tests.Average(x => x.Connect);
            result.Add($"最近候选均值 · DNS {dns:F0} ms · TCP + TLS {tls:F0} ms");
            result.Add(dns > tls ? "解析用时占比较高，建议重新优选 DNS" : "连接阶段占比较高，可在网站面板比较不同线路");
        }
        else result.Add("尚无可用 DNS 样本，可先运行智能 DNS 优选");
        diagnosis = string.Join("\n", result);
    }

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
        Send(new JsonObject
        {
            ["kind"] = "localPortReply",
            ["request"] = Int(message, "request"),
            ["configured"] = StrategyNumber("Port"),
            ["port"] = JsonNodes.Value(core?.ProxyPort),
            ["error"] = problem
        });
    }

    private async Task NetworkToolsAsync(string op, JsonElement message)
    {
        if (op == "exportReport")
        {
            if (VaultFiles is not { } files) return;
            var path = files.ChooseSave($"HiProx-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            if (path is not null)
            {
                files.WriteFile(path, Encoding.UTF8.GetBytes($"HiProx {MacVersion} · {DateTime.Now}\n{toolsResult}\n系统代理 {ownedSystemProxy} · TUN {core?.TunActive == true}"));
                Publish("已导出网络诊断报告。");
            }
            return;
        }
        if (op == "repairNetwork")
        {
            if (siteStop is not null || speedStop is not null) { Publish("请先结束测速或站点检测。"); return; }
            if (core?.TunActive == true) await ToggleTunAsync(false).ConfigureAwait(false);
            if (core?.TunActive == true) return;
            if (proxyRestorePending && systemProxy is not null)
            {
                try { await systemProxy.RestoreAsync().ConfigureAwait(false); }
                catch (Exception error) when (IsProfileError(error))
                { Publish("旧代理设置未能恢复，请检查 macOS 网络设置。"); return; }
                proxyRestorePending = false;
            }
            var before = strategy.DeepClone().AsObject();
            var enabled = smartDns;
            var oldPort = StrategyNumber("Port");
            try
            {
                VaultSnapshotBeforeChange("settings");
                strategy["Dns"] = strategy["NodeDns"] = "";
                smartDns = false;
                if (oldPort != 0 && (core == null || core.Dead || oldPort != core.ProxyPort))
                {
                    try { var ports = CoreProcess.ReserveMixedPort(oldPort); ports.Tcp.Dispose(); ports.Udp.Dispose(); }
                    catch (IOException) { strategy["Port"] = 0; }
                }
                if (core?.Dead == true) { await core.DisposeAsync(); core = null; }
                if (core == null && active != null)
                {
                    nextCachedStart = default;
                    if (!await StartCachedCoreAsync(DateTime.UtcNow, lifetime.Token)) throw new IOException("内核无法启动");
                }
                else if (core is not null) await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token);
                if (core != null && Connected && !await RoutesReadyAsync(core, lifetime.Token))
                    throw new IOException("修复后线路仍不可用");
                SaveProfile(sources, lines, active, pinned);
                SafeStart = false;
                dnsVerified = false;
                Publish(oldPort != StrategyNumber("Port") ? "固定端口不可用，已自动分配端口并恢复默认解析。" : "已恢复默认解析设置。");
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
            using var http = new HttpClient(new HttpClientHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{core.ProxyPort}"),
                AllowAutoRedirect = false,
                UseCookies = false
            });
            try { report.Add("代理 HTTP · " + (await SiteRequestAsync(http, host, token).ConfigureAwait(false))["State"]); }
            catch (OperationCanceledException) { report.Add("代理 HTTP · 超时"); }
        }
        toolsResult = string.Join(Environment.NewLine, report);
        Publish();
    }
}
