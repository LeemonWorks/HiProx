using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class CoreProcess
{
    private string? tunDirectory;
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
        foreach (var address in new[] { "1.1.1.1", "208.67.222.222", "2606:4700:4700::1111" })
        {
            using var query = Process.Start(new ProcessStartInfo("/sbin/route")
            {
                ArgumentList = { "-n", "get", address.Contains(':') ? "-inet6" : "-inet", address },
                UseShellExecute = false, RedirectStandardOutput = true
            }) ?? throw new IOException("无法读取 TUN 路由。");
            var result = await query.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
            await query.WaitForExitAsync(token).ConfigureAwait(false);
            if (query.ExitCode != 0 || !result.Split('\n').Any(line => line.Trim() == "interface: " + adapter.Name)) return false;
        }
        return true;
    }

    private void RemoveTunDirectory()
    {
        if (tunDirectory is null) return;
        foreach (var file in new[] { "tun", "pending", "fd", "ready", "active" })
            File.Delete(Path.Combine(tunDirectory, file));
        Directory.Delete(tunDirectory);
        tunDirectory = null;
    }

    internal async Task EnableTunAsync(string executable, string selected, string stack, int mtu, int udpTimeout, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() || tunDirectory is null) throw new PlatformNotSupportedException();
        if (mtu == 0) mtu = 1500;
        var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "hiprox-tun");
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
              set setup to "set -eu; d=$(/usr/bin/mktemp -d /private/var/tmp/hiprox.XXXXXXXX); trap '/bin/rm -f \"$d/service\"; /bin/rmdir \"$d\"' EXIT; /usr/bin/install -m 500 " & src & " \"$d/service\"; actual=$(/usr/bin/shasum -a 256 \"$d/service\"); test \"${actual%% *}\" = " & expected & "; \"$d/service\" " & endpoint & " " & ownerPid & " " & linkMtu
              do shell script setup with administrator privileges
            end run
            """;
        var start = new ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var arg in new[] { "-e", authorization, helper, digest, Path.Combine(tunDirectory, "tun"), ProcessId.ToString(), mtu.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        using var service = Process.Start(start) ?? throw new IOException("无法启动 TUN 授权");
        await CompleteTunAsync(service, selected, stack, mtu, udpTimeout, token).ConfigureAwait(false);
    }

    internal async Task CompleteTunAsync(Process service, string selected, string stack, int mtu, int udpTimeout, CancellationToken token)
    {
        if (tunDirectory is null) throw new IOException("TUN 尚未准备好");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var fdFile = Path.Combine(tunDirectory, "fd");
            while (!File.Exists(fdFile))
            {
                if (service.HasExited) throw new IOException("TUN 授权取消或服务启动失败");
                await Task.Delay(75, timeout.Token).ConfigureAwait(false);
            }
            if (!int.TryParse(await File.ReadAllTextAsync(fdFile, timeout.Token), out var fd) || fd < 3)
                throw new IOException("TUN 描述符无效");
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
            await PutConfigAsync(next, timeout.Token).ConfigureAwait(false);
            await SelectLineAsync(selected, timeout.Token).ConfigureAwait(false);
            using var state = JsonDocument.Parse(await Control.GetStringAsync("configs", timeout.Token));
            if (!state.RootElement.TryGetProperty("tun", out var tun) ||
                !tun.TryGetProperty("enable", out var enabled) || enabled.ValueKind != JsonValueKind.True)
                throw new IOException("Core 未确认 TUN 已启动");
            if (tun.GetProperty("mtu").GetInt32() != mtu ||
                (udpTimeout > 0 && tun.GetProperty("udp-timeout").GetInt32() != udpTimeout))
                throw new IOException("Core 未确认 TUN 参数");
            await File.WriteAllTextAsync(Path.Combine(tunDirectory, "ready"), "1", timeout.Token);
            await service.WaitForExitAsync(timeout.Token);
            if (service.ExitCode != 0) throw new IOException("TUN 服务未能配置路由");
            for (var i = 0; i < 20 && !TunActive; i++) await Task.Delay(50, timeout.Token);
            if (!TunActive) throw new IOException("TUN 服务握手失败");
            configuration = next;
        }
        finally
        {
            if (!service.HasExited) service.Kill();
        }
    }
}
