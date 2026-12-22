using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed class CoreProcess : IAsyncDisposable
{
    private const string MainGroup = "HiProx-Session";
    private const string BenchmarkGroup = "HiProx-Benchmark";
    private readonly Process process;
    private readonly DirectoryInfo directory;
    private bool stopped;
    public HttpClient Control { get; }
    public int ProxyPort { get; }
    private int BenchmarkPort { get; }
    public int ProcessId => process.Id;

    private CoreProcess(Process process, DirectoryInfo directory, HttpClient control, int proxyPort, int benchmarkPort)
    {
        this.process = process;
        this.directory = directory;
        Control = control;
        ProxyPort = proxyPort;
        BenchmarkPort = benchmarkPort;
    }

    public static async Task<CoreProcess> StartAsync(
        string executable, IReadOnlyList<Dictionary<string, object>> nodes, CancellationToken cancellationToken)
    {
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable))
            throw new FileNotFoundException("找不到 HiProx Core", executable);

        // Reserve both loopback ports together. The Core is the listener after handoff.
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        using var benchmark = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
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
            ["proxies"] = JsonNodes.FromStrings(nodes.Select(node => (string)node["name"]))
        };
        var groups = new JsonArray();
        groups.Add((JsonNode?)Group(MainGroup));
        groups.Add((JsonNode?)Group(BenchmarkGroup));
        var listeners = new JsonArray();
        listeners.Add((JsonNode?)new JsonObject
        {
            ["name"] = "hiprox-benchmark", ["type"] = "http", ["listen"] = "127.0.0.1",
            ["port"] = benchmarkPort.ToString(System.Globalization.CultureInfo.InvariantCulture), ["proxy"] = BenchmarkGroup
        });
        var config = new JsonObject
        {
            ["mixed-port"] = proxyPort,
            ["allow-lan"] = false,
            ["bind-address"] = "127.0.0.1",
            ["external-controller"] = $"127.0.0.1:{controlPort}",
            ["secret"] = secret,
            ["mode"] = "rule",
            ["log-level"] = "error",
            ["profile"] = new JsonObject(),
            ["proxies"] = JsonNodes.FromMaps(nodes),
            ["proxy-groups"] = groups,
            ["listeners"] = listeners,
            ["rules"] = JsonNodes.FromStrings(["MATCH," + MainGroup])
        };

        cancellationToken.ThrowIfCancellationRequested();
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
            Timeout = TimeSpan.FromSeconds(6)
        };
        control.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var core = new CoreProcess(process, directory, control, proxyPort, benchmarkPort);
        var started = false;
        try
        {
            proxy.Stop();
            controller.Stop();
            benchmark.Stop();
            started = process.Start();
            if (!started) throw new IOException("无法启动 HiProx Core");

            // Drain both streams without logging imported addresses or credentials.
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.StandardInput.WriteAsync(config.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.DisposeAsync().ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await core.WaitForReadyAsync(nodes, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("HiProx Core 本机控制接口或混合代理端口未就绪");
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
                directory.Delete(true);
            }
            throw;
        }
    }

    public Task SelectLineAsync(string id, CancellationToken token) => SelectAsync(MainGroup, id, token);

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

    private async Task WaitForReadyAsync(IReadOnlyList<Dictionary<string, object>> nodes, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (process.HasExited) throw new IOException($"HiProx Core 已结束（退出码 {process.ExitCode}）");
            try
            {
                using var response = await Control.GetAsync("proxies", token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
                    if (json.RootElement.TryGetProperty("proxies", out var actual) &&
                        nodes.All(node => actual.TryGetProperty((string)node["name"], out _)))
                    {
                        using var listener = new TcpClient();
                        await listener.ConnectAsync(IPAddress.Loopback, ProxyPort, token).ConfigureAwait(false);
                        using var test = new TcpClient();
                        await test.ConnectAsync(IPAddress.Loopback, BenchmarkPort, token).ConfigureAwait(false);
                        return;
                    }
                }
            }
            catch (HttpRequestException) { }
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
        directory.Refresh();
        if (directory.Exists) directory.Delete(true);
    }
}
