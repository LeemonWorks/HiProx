using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class CoreProcess : IAsyncDisposable
{
    internal const string MainGroup = "HiProx-Session";
    private const string BenchmarkGroup = "HiProx-Benchmark";
    private readonly Process process;
    private readonly DirectoryInfo directory;
    private JsonObject configuration;
    private bool stopped;
    private string readiness = "控制接口";
    private volatile bool bindFailed;
    private sealed class ListenerException() : IOException("HiProx Core 本地监听端口被占用。");

    private void CheckListener(object sender, DataReceivedEventArgs args)
    {
        if (args.Data is not { } data) return;
        if (data.Contains("Start Mixed(http+socks) server error:") || data.Contains("External controller listen error:") ||
            data.Contains("Listener hiprox-site listen err:") || data.Contains("Listener hiprox-benchmark listen err:")) bindFailed = true;
    }

    internal static (TcpListener Tcp, UdpClient Udp) ReserveMixedPort(int port)
    {
        for (var attempt = 0; ; attempt++)
        {
            // TCP's ephemeral range may overlap an entire UDP reservation. Spread retries across ports.
            var requested = port == 0 && attempt > 0 ? RandomNumberGenerator.GetInt32(10240, 49152) : port;
            var tcp = new TcpListener(IPAddress.Loopback, requested);
            try
            {
                tcp.Start();
                var udp = new UdpClient((IPEndPoint)tcp.LocalEndpoint);
                return (tcp, udp);
            }
            catch (SocketException error)
            {
                tcp.Dispose();
                if (port != 0 || attempt >= 9) throw new IOException("本地 TCP 或 UDP 端口不可用。", error);
            }
        }
    }
    public HttpClient Control { get; }
    public int ProxyPort { get; private set; }
    private int BenchmarkPort { get; }
    private const string SiteGroup = "HiProx-Site";
    private SiteProxy siteProxy = null!;
    public int ProcessId => process.Id;
    internal bool Dead => stopped || process.HasExited;

    private CoreProcess(Process process, DirectoryInfo directory, HttpClient control, int proxyPort, int benchmarkPort, JsonObject configuration)
    {
        this.process = process;
        this.directory = directory;
        Control = control;
        ProxyPort = proxyPort;
        BenchmarkPort = benchmarkPort;
        this.configuration = configuration;
    }

    internal static string GeoPath(string executable) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "..", "Resources", "Country.mmdb");

    public static Task<CoreProcess> StartAsync(
        string executable, IReadOnlyList<Dictionary<string, object>> nodes, CancellationToken cancellationToken,
        JsonObject? settings = null, bool prepareTun = false) =>
        StartAsync(executable, nodes, cancellationToken, settings, prepareTun, null);

    internal static async Task<CoreProcess> StartAsync(
        string executable, IReadOnlyList<Dictionary<string, object>> nodes, CancellationToken cancellationToken,
        JsonObject? settings, bool prepareTun, TunDiagnostic? tunDiagnostic)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await StartOnceAsync(executable, nodes, cancellationToken, settings, prepareTun, tunDiagnostic).ConfigureAwait(false); }
            catch (ListenerException) when (attempt < 2)
            {
                // A listener can lose its reserved port during process startup. Keep any configured port on retry.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static async Task<CoreProcess> StartOnceAsync(string executable, IReadOnlyList<Dictionary<string, object>> nodes,
        CancellationToken cancellationToken, JsonObject? settings, bool prepareTun, TunDiagnostic? tunDiagnostic)
    {
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable))
            throw new FileNotFoundException("找不到 HiProx Core", executable);

        // The mixed listener shuts down TCP too if its UDP bind fails.
        var pair = ReserveMixedPort(settings?["mixed-port"]?.GetValue<int>() ?? 0);
        using var proxy = pair.Tcp;
        using var udp = pair.Udp;
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        using var benchmark = new TcpListener(IPAddress.Loopback, 0);
        using var check0 = new TcpListener(IPAddress.Loopback, 0);
        using var check1 = new TcpListener(IPAddress.Loopback, 0);
        using var check2 = new TcpListener(IPAddress.Loopback, 0);
        using var site = new TcpListener(IPAddress.Loopback, 0);
        site.Start();
        var sitePort = ((IPEndPoint)site.LocalEndpoint).Port;
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        controller.Start();
        benchmark.Start();
        var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
        var controlPort = ((IPEndPoint)controller.LocalEndpoint).Port;
        var benchmarkPort = ((IPEndPoint)benchmark.LocalEndpoint).Port;
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        JsonObject Group(string name) => new()
        {
            ["name"] = name,
            ["type"] = "select",
            ["proxies"] = JsonNodes.FromStrings(name == MainGroup
                ? nodes.Select(node => (string)node["name"]).Append("REJECT")
                : nodes.Select(node => (string)node["name"]))
        };
        var groups = new JsonArray();
        groups.Add((JsonNode?)Group(MainGroup));
        groups.Add((JsonNode?)Group(BenchmarkGroup));
        groups.Add((JsonNode?)Group(SiteGroup));
        var listeners = new JsonArray();
        listeners.Add((JsonNode?)new JsonObject
        {
            ["name"] = "hiprox-benchmark", ["type"] = "http", ["listen"] = "127.0.0.1",
            ["port"] = benchmarkPort.ToString(System.Globalization.CultureInfo.InvariantCulture), ["proxy"] = BenchmarkGroup
        });
        listeners.Add((JsonNode)new JsonObject
        {
            ["name"] = "hiprox-site", ["type"] = "http", ["listen"] = "127.0.0.1",
            ["port"] = sitePort.ToString(System.Globalization.CultureInfo.InvariantCulture), ["proxy"] = SiteGroup,
            ["users"] = new JsonArray(new JsonObject { ["username"] = "site", ["password"] = password })
        });
        var checks = new[] { check0, check1, check2 };
        for (int lane = 0; lane < checks.Length; lane++)
        {
            checks[lane].Start();
            var name = "HiProx-Check" + lane;
            groups.Add((JsonNode)Group(name));
            listeners.Add((JsonNode)new JsonObject
            {
                ["name"] = name, ["type"] = "http", ["listen"] = "127.0.0.1",
                ["port"] = ((IPEndPoint)checks[lane].LocalEndpoint).Port.ToString(), ["proxy"] = name,
                ["users"] = new JsonArray(new JsonObject { ["username"] = "check", ["password"] = password })
            });
        }
        var config = new JsonObject
        {
            ["unified-delay"] = true, ["find-process-mode"] = "strict",
            ["mixed-port"] = proxyPort,
            ["allow-lan"] = false,
            ["bind-address"] = "127.0.0.1",
            ["external-controller"] = $"127.0.0.1:{controlPort}",
            ["secret"] = secret,
            ["mode"] = "rule",
            ["log-level"] = "error",
            ["profile"] = new JsonObject { ["store-selected"] = false },
            ["proxies"] = JsonNodes.FromMaps(nodes),
            ["proxy-groups"] = groups,
            ["listeners"] = listeners,
            ["rules"] = JsonNodes.FromStrings(["MATCH," + MainGroup])
        };
        ApplySettings(config, settings);

        cancellationToken.ThrowIfCancellationRequested();
        if (prepareTun && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var directory = Directory.CreateTempSubdirectory("hiprox-phase1-");
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = directory.FullName,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add("-d");
        process.StartInfo.ArgumentList.Add(directory.FullName);
        process.StartInfo.ArgumentList.Add("-f");
        process.StartInfo.ArgumentList.Add("-");
        var control = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{controlPort}/"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        control.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var core = new CoreProcess(process, directory, control, proxyPort, benchmarkPort, config)
        { TunDiagnostic = tunDiagnostic };
        core.siteProxy = new SiteProxy(sitePort, Convert.ToBase64String(Encoding.ASCII.GetBytes("site:" + password)));
        var started = false;
        try
        {
            if (File.Exists(GeoPath(executable)))
                File.Copy(GeoPath(executable), Path.Combine(directory.FullName, "Country.mmdb"));
            if (prepareTun)
            {
                core.tunDirectory = "/private/tmp/hiprox-" + Guid.NewGuid().ToString("N");
                if (OperatingSystem.IsMacOS())
                    Directory.CreateDirectory(core.tunDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                process.StartInfo.Environment["HIPROX_TUN_SESSION"] = core.tunDirectory;
            }
            udp.Dispose();
            proxy.Stop();
            controller.Stop();
            benchmark.Stop();
            site.Stop();
            foreach (var check in checks) check.Stop();
            started = process.Start();
            if (!started) throw new IOException("无法启动 HiProx Core");

            // Drain both streams without logging imported addresses or credentials.
            process.OutputDataReceived += core.CheckListener;
            process.ErrorDataReceived += core.CheckListener;
            if (tunDiagnostic is not null)
            {
                tunDiagnostic.Record("candidate-started", process.Id);
                process.ErrorDataReceived += core.ReadTunDiagnostic;
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.StandardInput.WriteAsync(config.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.DisposeAsync().ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await core.WaitForReadyAsync(nodes, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException($"HiProx Core 等待{core.readiness}超时");
            }
            return core;
        }
        catch
        {
            if (started) await core.DisposeAsync().ConfigureAwait(false);
            else
            {
                control.Dispose();
                process.Dispose();
                await DeleteRuntimeDirectoryAsync(directory).ConfigureAwait(false);
                core.RemoveTunDirectory();
            }
            throw;
        }
    }

    public Task SelectLineAsync(string id, CancellationToken token) => SelectAsync(MainGroup, id, token);

    internal async Task<SiteProxy> BindSiteAsync(string id, CancellationToken token)
    {
        await SelectAsync(SiteGroup, id, token).ConfigureAwait(false);
        return siteProxy;
    }

    internal string SitePolicy(string host)
    {
        var policy = SiteProbe.Policy(configuration["rules"]!.AsArray()
            .Select(row => row!.GetValue<string>()), host, Path.GetFileName(Environment.ProcessPath) ?? "");
        if (policy is not ("AI" or "GOOGLE")) return policy;
        return configuration["proxy-groups"]!.AsArray().First(g => g!["name"]!.ToString() == policy)!["proxies"]![0]!.ToString();
    }

    internal async Task SelectServiceAsync(string group, string id, CancellationToken token)
    {
        var choices = configuration["proxy-groups"]!.AsArray().First(g => g!["name"]!.ToString() == group)!["proxies"]!.AsArray();
        await SelectAsync(group, id, token).ConfigureAwait(false);
        var index = choices.Select(n => n!.ToString()).ToList().IndexOf(id);
        if (index >= 0) choices.RemoveAt(index);
        choices.Insert(0, JsonValue.Create(id));
    }

    internal async Task<HttpClient> OpenCheckAsync(int lane, string id, CancellationToken token)
    {
        var name = "HiProx-Check" + lane;
        var listener = configuration["listeners"]!.AsArray().First(x => x!["name"]!.ToString() == name)!;
        var proxy = new WebProxy($"http://127.0.0.1:{listener["port"]}")
        {
            Credentials = new NetworkCredential("check", listener["users"]![0]!["password"]!.ToString())
        };
        await SelectAsync(name, id, token).ConfigureAwait(false);
        return new HttpClient(new HttpClientHandler { Proxy = proxy, UseCookies = false, AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = 128 };
    }

    public async Task<HttpClient> OpenBenchmarkAsync(string id, CancellationToken token)
    {
        await SelectAsync(BenchmarkGroup, id, token).ConfigureAwait(false);
        return new HttpClient(new SocketsHttpHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{BenchmarkPort}"),
            UseProxy = true, UseCookies = false, AllowAutoRedirect = false, MaxResponseDrainSize = 0
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private async Task SelectAsync(string group, string id, CancellationToken token)
    {
        using var content = new StringContent(new JsonObject { ["name"] = id }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Control.PutAsync("proxies/" + group, content, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    internal async Task ReconfigureAsync(JsonObject settings, string? selected, CancellationToken token, string? previous = null)
    {
        var next = configuration.DeepClone().AsObject();
        ApplySettings(next, settings);
        await ApplyConfigurationAsync(next, selected, previous ?? selected, token).ConfigureAwait(false);
    }

    internal Task UpdateNodesAsync(Dictionary<string, object>[] nodes, JsonObject settings, string selected, string previous, CancellationToken token)
    {
        var next = configuration.DeepClone().AsObject();
        next["proxies"] = JsonNodes.FromMaps(nodes);
        var names = nodes.Select(node => (string)node["name"]).ToArray();
        foreach (var group in next["proxy-groups"]!.AsArray())
            group!["proxies"] = JsonNodes.FromStrings(group["name"]!.GetValue<string>() == MainGroup
                ? names.Append("REJECT") : names);
        ApplySettings(next, settings);
        return ApplyConfigurationAsync(next, selected, previous, token);
    }

    private async Task ApplyConfigurationAsync(JsonObject next, string? selected, string? previous, CancellationToken token)
    {
        try
        {
            await PutConfigAsync(next, token).ConfigureAwait(false);
            if (selected is not null) await SelectLineAsync(selected, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await PutConfigAsync(configuration, rollback.Token).ConfigureAwait(false);
            if (previous is not null) await SelectLineAsync(previous, rollback.Token).ConfigureAwait(false);
            throw;
        }
        configuration = next;
    }

    internal async Task ChangePortAsync(int port, string? selected, CancellationToken token, bool verifyUnchanged = false)
    {
        if (port == ProxyPort && !verifyUnchanged) return;
        if (port == 0)
        {
            var pair = ReserveMixedPort(0);
            using var probe = pair.Tcp;
            using var udp = pair.Udp;
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var next = configuration.DeepClone().AsObject();
        next["mixed-port"] = port;
        try
        {
            await PutConfigAsync(next, token, true).ConfigureAwait(false);
            await VerifyProxyPortAsync(port, token).ConfigureAwait(false);
            if (selected is not null) await SelectLineAsync(selected, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException or HttpRequestException or OperationCanceledException or JsonException)
        {
            using var rollback = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try
            {
                await PutConfigAsync(configuration, rollback.Token, true).ConfigureAwait(false);
                await VerifyProxyPortAsync(ProxyPort, rollback.Token).ConfigureAwait(false);
                if (selected is not null) await SelectLineAsync(selected, rollback.Token).ConfigureAwait(false);
            }
            catch (Exception restoreError) when (restoreError is IOException or SocketException or HttpRequestException or OperationCanceledException or JsonException)
            { throw new IOException("代理端口切换失败，且内核未确认恢复原配置。", new AggregateException(error, restoreError)); }
            throw;
        }
        configuration = next;
        ProxyPort = port;
    }

    private async Task VerifyProxyPortAsync(int port, CancellationToken token)
    {
        using var state = JsonDocument.Parse(await Control.GetStringAsync("configs", token).ConfigureAwait(false));
        if (!state.RootElement.TryGetProperty("mixed-port", out var actual) || !actual.TryGetInt32(out var value) || value != port)
            throw new IOException($"Core 未能监听本地代理端口 {port}，请检查端口占用。");
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
    }

    private async Task PutConfigAsync(JsonObject candidate, CancellationToken token, bool force = false)
    {
        var body = new JsonObject { ["payload"] = candidate.ToJsonString() };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Control.PutAsync(force ? "configs?force=true" : "configs", content, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static void ApplySettings(JsonObject config, JsonObject? settings)
    {
        if (settings is null) return;
        var groups = config["proxy-groups"]!.AsArray();
        foreach (var name in new[] { "GOOGLE", "AI" })
        {
            var old = groups.FirstOrDefault(g => g!["name"]!.ToString() == name);
            if (old != null) groups.Remove(old);
            if (settings[name]?.ToString() is not { Length: > 0 } selected) continue;
            var names = config["proxies"]!.AsArray().Select(n => n!["name"]!.ToString());
            groups.Add((JsonNode)new JsonObject { ["name"] = name, ["type"] = "select",
                ["proxies"] = JsonNodes.FromStrings(names.Prepend(selected).Distinct().Append("REJECT")) });
        }
        foreach (var key in new[] { "rules", "dns", "ipv6", "tcp-concurrent", "keep-alive-interval", "keep-alive-idle" })
        {
            if (settings.TryGetPropertyValue(key, out var value)) config[key] = value?.DeepClone();
            else if (key is "keep-alive-interval" or "keep-alive-idle") config.Remove(key);
        }
    }

    private async Task WaitForReadyAsync(IReadOnlyList<Dictionary<string, object>> nodes, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (bindFailed) throw new ListenerException();
            if (process.HasExited) throw new IOException($"HiProx Core 已结束（退出码 {process.ExitCode}）");
            try
            {
                readiness = "控制接口";
                using var response = await Control.GetAsync("proxies", token).ConfigureAwait(false);
                readiness = "代理组 " + (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
                    if (json.RootElement.TryGetProperty("proxies", out var actual) &&
                        nodes.All(node => actual.TryGetProperty((string)node["name"], out _)))
                    {
                        readiness = "混合端口";
                        using var listener = new TcpClient();
                        await listener.ConnectAsync(IPAddress.Loopback, ProxyPort, token).ConfigureAwait(false);
                        readiness = "测速端口";
                        using var test = new TcpClient();
                        await test.ConnectAsync(IPAddress.Loopback, BenchmarkPort, token).ConfigureAwait(false);
                        readiness = "网站检测端口";
                        using var site = new TcpClient();
                        await site.ConnectAsync(IPAddress.Loopback, siteProxy.Port, token).ConfigureAwait(false);
                        return;
                    }
                }
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (SocketException) { }
            await Task.Delay(100, token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!stopped)
        {
            Control.Dispose();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            process.Dispose();
            stopped = true;
        }
        RemoveTunDirectory();
        await DeleteRuntimeDirectoryAsync(directory).ConfigureAwait(false);
    }

    private static async Task DeleteRuntimeDirectoryAsync(DirectoryInfo directory)
    {
        // File mappings can outlive process exit briefly on the Windows test host.
        for (int attempt = 0; ; attempt++)
        {
            directory.Refresh();
            if (!directory.Exists) return;
            try { directory.Delete(true); return; }
            catch (IOException) when (OperatingSystem.IsWindows() && attempt < 5)
            {
                await Task.Delay(40 << attempt).ConfigureAwait(false);
            }
        }
    }
}
