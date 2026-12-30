using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class CoreProcess
{
    private static string BrokerSetup(string core) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(core))!, "..", "Resources", "install-tun-service.sh"));

    internal static bool SupportsTunBroker(string core) => File.Exists(BrokerSetup(core));

    private static ProcessStartInfo TunProcess(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static async Task<(int Code, string Output, string Error)> RunTunCommandAsync(
        ProcessStartInfo start, CancellationToken token)
    {
        using var process = Process.Start(start) ?? throw new IOException("无法启动 TUN 授权服务。");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }

    private async Task EnableBrokeredTunAsync(string executable, string helper, string selected,
        string stack, int mtu, int udpTimeout, CancellationToken token)
    {
        var status = await RunTunCommandAsync(TunProcess(helper, "--broker-check"), token).ConfigureAwait(false);
        TunDiagnostic?.Record("broker-check", ProcessId, $"exit_code={status.Code}");
        if (status.Code is 17 or 18)
        {
            await AuthorizeNetworkServiceAsync(executable, token).ConfigureAwait(false);
            status = await RunTunCommandAsync(TunProcess(helper, "--broker-check"), token).ConfigureAwait(false);
        }
        if (status.Code != 0)
            throw new IOException("无法连接已授权的 TUN 网络服务，请检查 macOS 登录项设置。");

        var start = TunProcess(helper, "--broker-request", TunSocket!, ProcessId.ToString(CultureInfo.InvariantCulture),
            mtu.ToString(CultureInfo.InvariantCulture));
        using var service = Process.Start(start) ?? throw new IOException("无法连接 TUN 网络服务。");
        TunDiagnostic?.Record("broker-request-started", ProcessId, $"client_pid={service.Id}");
        await CompleteTunAsync(service, selected, stack, mtu, udpTimeout, token).ConfigureAwait(false);
    }

    internal static async Task AuthorizeNetworkServiceAsync(string executable, CancellationToken token)
    {
        var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "hiprox-tun");
        using var approval = CancellationTokenSource.CreateLinkedTokenSource(token);
        approval.CancelAfter(TimeSpan.FromSeconds(90));
        try { await ChangeBrokerAsync(executable, helper, remove: false, approval.Token).ConfigureAwait(false); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new IOException("等待网络服务授权超时。", error); }
    }

    internal static async Task<bool> TryChangeProxyThroughBrokerAsync(string executable, int? port)
    {
        if (!SupportsTunBroker(executable)) return false;
        var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "hiprox-tun");
        var request = port is { } value
            ? TunProcess(helper, "--broker-proxy-set", value.ToString(CultureInfo.InvariantCulture))
            : TunProcess(helper, "--broker-proxy-restore");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(port.HasValue ? 65 : 45));
        try
        {
            var result = await RunTunCommandAsync(request, timeout.Token).ConfigureAwait(false);
            return result.Code switch
            {
                0 => true,
                17 or 18 => false,
                19 => throw new IOException("已取消开启系统代理。"),
                _ => throw new IOException(port.HasValue
                    ? "网络服务未能应用系统代理。请检查网络设置和服务状态。"
                    : "网络服务未能恢复系统代理。请检查网络设置和服务状态。")
            };
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
        {
            throw new IOException("等待网络服务处理系统代理超时。", error);
        }
    }

    internal static async Task RemoveTunBrokerAsync(string executable, CancellationToken token)
    {
        var helper = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "hiprox-tun");
        using var approval = CancellationTokenSource.CreateLinkedTokenSource(token);
        approval.CancelAfter(TimeSpan.FromSeconds(90));
        try { await ChangeBrokerAsync(executable, helper, remove: true, approval.Token).ConfigureAwait(false); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        { throw new IOException("等待撤销 TUN 网络服务授权超时。", error); }
    }

    private static async Task ChangeBrokerAsync(string executable, string helper, bool remove, CancellationToken token)
    {
        var installer = BrokerSetup(executable);
        var scriptDigest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(installer, token))).ToLowerInvariant();
        var helperDigest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(helper, token))).ToLowerInvariant();
        var coreHash = "";
        if (!remove)
        {
            var bundle = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(executable))!, "..", ".."));
            var integrity = await RunTunCommandAsync(TunProcess("/usr/bin/codesign", "--verify", "--deep", "--strict", bundle),
                token).ConfigureAwait(false);
            if (integrity.Code != 0) throw new IOException("HiProx 应用签名完整性校验失败，未请求管理员授权。");
            var signature = await RunTunCommandAsync(TunProcess("/usr/bin/codesign", "--display", "--verbose=4",
                Path.GetFullPath(executable)), token).ConfigureAwait(false);
            var match = Regex.Match(signature.Error, @"(?m)^CDHash=([a-f0-9]{40})$");
            if (signature.Code != 0 || !match.Success) throw new IOException("无法确认本版 TUN 内核的签名身份。");
            coreHash = match.Groups[1].Value;
        }
        const string request = """
            on run args
              set installer to quoted form of item 1 of args
              set installerHash to quoted form of item 2 of args
              set helper to quoted form of item 3 of args
              set helperHash to quoted form of item 4 of args
              set uid to quoted form of item 5 of args
              set coreHash to quoted form of item 6 of args
              set removeService to item 7 of args is "remove"
              set setup to "set -eu; umask 077; d=$(/usr/bin/mktemp -d /private/var/tmp/hiprox.XXXXXXXX); trap '/bin/rm -f \"$d/install\" \"$d/service\" \"$d/com.leemonworks.hiprox.tun.previous\" \"$d/com.leemonworks.hiprox.tun.plist.previous\"; /bin/rmdir \"$d\"' EXIT; copy_checked() { /usr/bin/install -m 500 \"$1\" \"$2\"; result=$(/usr/bin/shasum -a 256 \"$2\"); test \"${result%% *}\" = \"$3\"; }; copy_checked " & installer & " \"$d/install\" " & installerHash
              if removeService then
                do shell script setup & "; /usr/bin/env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin /bin/bash \"$d/install\" remove" with prompt "HiProx 请求撤销 TUN 网络服务授权。" with administrator privileges
              else
                set setup to setup & "; copy_checked " & helper & " \"$d/service\" " & helperHash & "; /usr/bin/env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin /bin/bash \"$d/install\" " & uid & " " & coreHash
                do shell script setup with prompt "HiProx 请求为此版本授权网络服务，用于 TUN 和本机系统代理。" with administrator privileges
              end if
            end run
            """;
        var result = await RunTunCommandAsync(TunProcess("/usr/bin/osascript", "-e", request, installer, scriptDigest,
            helper, helperDigest, GetTunUserId().ToString(CultureInfo.InvariantCulture), coreHash,
            remove ? "remove" : "install"), token).ConfigureAwait(false);
        if (result.Code == 0) return;
        if (result.Error.Contains("(-128)", StringComparison.Ordinal)) throw new IOException("已取消网络服务管理员授权。");
        throw new IOException(remove ? "撤销网络服务授权失败。" : "网络服务授权或安装失败。");
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "getuid")]
    private static extern uint GetTunUserId();
}
