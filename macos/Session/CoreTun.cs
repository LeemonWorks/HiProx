using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class CoreProcess
{
    internal static IReadOnlyList<string> TunRouteTargets { get; } = ["1.1.1.1", "208.67.222.222", "2606:4700:4700::1111"];
    private string? tunDirectory;
    internal TunDiagnostic? TunDiagnostic { get; set; }

    private void ReadTunDiagnostic(object sender, DataReceivedEventArgs args)
    {
        if (args.Data is not { } line) return;
        if (line.StartsWith("HIPROX_TUN_CORE ", StringComparison.Ordinal) ||
            line.StartsWith("HIPROX_TUN_DNS ", StringComparison.Ordinal))
            TunDiagnostic?.Record("core-trace", ProcessId, line);
    }

    internal string? TunSocket => tunDirectory is null ? null : Path.Combine(tunDirectory, "tun");
    internal bool TunActive => tunDirectory is not null && !stopped && !process.HasExited &&
                               File.Exists(Path.Combine(tunDirectory, "active"));

    internal async Task<bool> TunRoutesValidAsync(CancellationToken token, bool isolated = false)
    {
        if (!TunActive) return false;
        var adapters = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
        var adapter = adapters.FirstOrDefault(n => n.Name.StartsWith("utun", StringComparison.Ordinal) &&
            n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Down &&
            n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == "198.18.0.1"));
        if (adapter == null) return false;
        if (isolated) return true;
        foreach (var address in TunRouteTargets)
        {
            var actual = await SystemRouteInterfaceAsync(address, token).ConfigureAwait(false);
            TunDiagnostic?.Record("route-lookup", ProcessId, $"target={address} expected={adapter.Name} actual={actual}");
            if (actual != adapter.Name) return false;
        }
        return true;
    }

    internal static async Task<string?> SystemRouteInterfaceAsync(string address, CancellationToken token)
    {
        using var query = Process.Start(new ProcessStartInfo("/sbin/route")
        {
            ArgumentList = { "-n", "get", address.Contains(':') ? "-inet6" : "-inet", address },
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new IOException("无法读取 TUN 路由。");
        var errors = query.StandardError.ReadToEndAsync(token);
        var result = await query.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
        await query.WaitForExitAsync(token).ConfigureAwait(false);
        await errors.ConfigureAwait(false);
        if (query.ExitCode != 0) return null;
        foreach (var line in result.Split('\n'))
        {
            var value = line.Trim();
            if (value.StartsWith("interface:", StringComparison.Ordinal)) return value["interface:".Length..].Trim();
        }
        return null;
    }

    private void RemoveTunDirectory()
    {
        if (tunDirectory is null) return;
        foreach (var file in new[] { "tun", "pending", "fd", "ready", "active" })
            File.Delete(Path.Combine(tunDirectory, file));
        Directory.Delete(tunDirectory);
        tunDirectory = null;
    }

    internal async Task EnableTunAsync(string executable, string selected, string stack, int mtu, int udpTimeout, CancellationToken token, bool perUse = false)
    {
        if (!OperatingSystem.IsMacOS() || tunDirectory is null) throw new PlatformNotSupportedException();
        if (mtu == 0) mtu = 1500;
        var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "hiprox-tun");
        if (!perUse && SupportsTunBroker(executable))
        {
            await EnableBrokeredTunAsync(executable, helper, selected, stack, mtu, udpTimeout, token).ConfigureAwait(false);
            return;
        }
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(helper, token))).ToLowerInvariant();
        // Copy into a root-only staging directory and check the exact bytes before execution.
        // All variable arguments are quoted by AppleScript, never interpolated into script source.
        const string authorization = """
            on run args
              set src to quoted form of item 1 of args
              set expected to quoted form of item 2 of args
              set endpoint to quoted form of item 3 of args
              set ownerPid to quoted form of item 4 of args
              set linkMtu to quoted form of item 5 of args
              set setup to "set -eu; fail() { echo HIPROX_TUN_STAGE=$1 >&2; exit 1; }; d=$(/usr/bin/mktemp -d /private/var/tmp/hiprox.XXXXXXXX) || fail staging; trap '/bin/rm -f \"$d/service\"; /bin/rmdir \"$d\"' EXIT; /usr/bin/install -m 500 " & src & " \"$d/service\" || fail staging; actual=$(/usr/bin/shasum -a 256 \"$d/service\") || fail checksum; test \"${actual%% *}\" = " & expected & " || fail checksum; \"$d/service\" " & endpoint & " " & ownerPid & " " & linkMtu
              do shell script setup with administrator privileges
            end run
            """;
        var start = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-e", authorization, helper, digest, Path.Combine(tunDirectory, "tun"), ProcessId.ToString(), mtu.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        using var service = Process.Start(start) ?? throw new IOException("无法启动 TUN 授权");
        TunDiagnostic?.Record("authorization-started", ProcessId, $"osascript_pid={service.Id}");
        await CompleteTunAsync(service, selected, stack, mtu, udpTimeout, token).ConfigureAwait(false);
    }

    internal async Task CompleteTunAsync(Process service, string selected, string stack, int mtu, int udpTimeout, CancellationToken token)
    {
        if (tunDirectory is null) throw new IOException("TUN 尚未准备好");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var diagnostics = service.StartInfo.RedirectStandardError
            ? service.StandardError.ReadToEndAsync(timeout.Token)
            : Task.FromResult("");
        var output = service.StartInfo.RedirectStandardOutput
            ? service.StandardOutput.ReadToEndAsync(timeout.Token)
            : Task.FromResult("");
        try
        {
            var fdFile = Path.Combine(tunDirectory, "fd");
            while (!File.Exists(fdFile))
            {
                if (service.HasExited) throw TunServiceError(await diagnostics.ConfigureAwait(false), service.ExitCode, waitingForDevice: true);
                await Task.Delay(75, timeout.Token).ConfigureAwait(false);
            }
            if (!int.TryParse(await File.ReadAllTextAsync(fdFile, timeout.Token), out var fd) || fd < 3)
                throw new IOException("TUN 描述符无效");
            TunDiagnostic?.Record("fd-observed", ProcessId);
            var next = configuration.DeepClone().AsObject();
            next["tun"] = new JsonObject
            {
                ["enable"] = true, ["file-descriptor"] = fd, ["mtu"] = mtu, ["strict-route"] = true,
                ["stack"] = stack, ["auto-route"] = false, ["auto-detect-interface"] = true,
                ["dns-mode"] = "hijack", ["dns-hijack"] = JsonNodes.FromStrings(["any:53", "tcp://any:53"]),
                ["inet4-address"] = JsonNodes.FromStrings(["198.18.0.1/30"]),
                ["inet6-address"] = JsonNodes.FromStrings(["fdfe:dcba:9876::1/126"])
            };
            if (udpTimeout != 0) next["tun"]!["udp-timeout"] = udpTimeout;
            JsonDocument state;
            try
            {
                await PutConfigAsync(next, timeout.Token).ConfigureAwait(false);
                await SelectLineAsync(selected, timeout.Token).ConfigureAwait(false);
                state = JsonDocument.Parse(await Control.GetStringAsync("configs", timeout.Token));
            }
            catch (HttpRequestException error)
            {
                var status = error.StatusCode is { } code ? $"（HTTP {(int)code}）" : "";
                throw new IOException($"Core 未能应用 TUN 配置{status}。", error);
            }
            using var configState = state;
            if (!configState.RootElement.TryGetProperty("tun", out var tun) ||
                !tun.TryGetProperty("enable", out var enabled) || enabled.ValueKind != JsonValueKind.True)
                throw new IOException("Core 未确认 TUN 已启动");
            if (!tun.TryGetProperty("mtu", out var reportedMtu) || reportedMtu.GetInt32() != mtu ||
                (udpTimeout > 0 && (!tun.TryGetProperty("udp-timeout", out var reportedTimeout) || reportedTimeout.GetInt32() != udpTimeout)))
                throw new IOException("Core 未确认 TUN 参数");
            await File.WriteAllTextAsync(Path.Combine(tunDirectory, "ready"), "1", timeout.Token);
            TunDiagnostic?.Record("ready-written", ProcessId);
            await service.WaitForExitAsync(timeout.Token);
            if (service.ExitCode != 0) throw TunServiceError(await diagnostics.ConfigureAwait(false), service.ExitCode, waitingForDevice: false);
            for (var i = 0; i < 20 && !TunActive; i++) await Task.Delay(50, timeout.Token);
            if (!TunActive) throw new IOException("TUN 服务握手失败");
            TunDiagnostic?.Record("active-observed", ProcessId);
            configuration = next;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new IOException("等待 TUN 授权或服务握手超时。", error);
        }
        finally
        {
            if (!service.HasExited)
            {
                TunDiagnostic?.Record("authorization-kill-requested", ProcessId);
                try { service.Kill(); }
                catch (InvalidOperationException) when (service.HasExited) { }
            }
            if (TunDiagnostic is { } trace)
            {
                if (service.HasExited)
                {
                    trace.Record("authorization-exit", ProcessId, $"exit_code={service.ExitCode}");
                    // The wrapper's streams carry the helper's own exit marker as well as OS errors.
                    try
                    {
                        await Task.WhenAll(output, diagnostics).WaitAsync(TimeSpan.FromMilliseconds(100))
                            .ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException)
                    { trace.Record("helper-output-incomplete", ProcessId, error: error); }
                }
                else trace.Record("authorization-exit-unobserved", ProcessId);
                if (output.IsCompletedSuccessfully && output.Result.Length != 0)
                    trace.Record("helper-stdout", ProcessId, output.Result);
                if (diagnostics.IsCompletedSuccessfully && diagnostics.Result.Length != 0)
                    trace.Record("helper-stderr", ProcessId, diagnostics.Result);
            }
        }
    }

    internal static IOException TunServiceError(string diagnostics, int exitCode, bool waitingForDevice)
    {
        if (diagnostics.Contains("(-128)", StringComparison.Ordinal))
            return new IOException("已取消 TUN 管理员授权。");
        var stage = Regex.Match(diagnostics, @"HIPROX_TUN_STAGE=([a-z0-9-]+)").Groups[1].Value;
        var message = stage switch
        {
            "confirmation" => "已取消开启 TUN。",
            "broker" => "已授权的 TUN 网络服务未完成网卡配置，请检查诊断记录。",
            "staging" => "无法准备 TUN 辅助程序。",
            "checksum" => "TUN 辅助程序校验失败。",
            "arguments" => "TUN 辅助程序拒绝启动参数。",
            "peer" => "TUN 辅助程序未能连接或确认 Core 进程。",
            "utun" => "TUN 辅助程序未能创建设备。",
            "ipv4-address" => "无法配置 TUN 的 IPv4 地址或 MTU。",
            "ipv6-address" => "无法配置 TUN 的 IPv6 地址。",
            "handoff" => "TUN 辅助程序与 Core 握手失败。",
            "ipv4-route" => "无法写入 TUN 的 IPv4 路由。",
            "ipv6-route" => "无法写入 TUN 的 IPv6 路由。",
            _ => waitingForDevice ? "管理员授权或 TUN 辅助程序启动未完成。" : "TUN 辅助程序未能完成路由配置。"
        };
        return new IOException($"{message}（退出码 {exitCode}）");
    }
}
