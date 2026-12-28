using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    // Core may include secrets in diagnostics. Return only the rejected row number.
    private async Task CheckImportAsync(List<Dictionary<string, object>> rows, List<string> issues)
    {
        if (rows.Count == 0) return;
        if (rows.Count > 3000) throw new InvalidDataException("节点总数超过 3000");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        var dir = Directory.CreateTempSubdirectory("hiprox-check-");
        try
        {
            for (var pass = 0; pass < 24 && rows.Count > 0; pass++)
            {
                var nodes = JsonNodes.FromMaps(rows.Select((r, i) => new Dictionary<string, object>(r) { ["name"] = "M" + (i + 1) }).ToArray());
                var payload = new JsonObject { ["proxies"] = nodes }.ToJsonString();
                using var child = Process.Start(new ProcessStartInfo(Path.GetFullPath(executable))
                {
                    ArgumentList = { "-d", dir.FullName, "-t", "-f", "-" }, WorkingDirectory = dir.FullName,
                    UseShellExecute = false, CreateNoWindow = true, StandardInputEncoding = new UTF8Encoding(false),
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                }) ?? throw new IOException("内核校验启动失败");
                try
                {
                    var output = child.StandardOutput.ReadToEndAsync(token);
                    var error = child.StandardError.ReadToEndAsync(token);
                    await child.StandardInput.WriteAsync(payload.AsMemory(), token).ConfigureAwait(false);
                    child.StandardInput.Close();
                    await child.WaitForExitAsync(token).ConfigureAwait(false);
                    var result = await output + await error;
                    if (child.ExitCode == 0) return;
                    var match = Regex.Match(result, @"proxy (\d+):");
                    if (!int.TryParse(match.Groups[1].Value, out var index) || index >= rows.Count)
                        throw new InvalidDataException("内核无法校验此配置，请检查协议参数");
                    issues.Add($"节点 {index + 1} · 内核不支持该配置，请检查协议、加密方式和密钥");
                    rows.RemoveAt(index);
                }
                finally { if (!child.HasExited) { child.Kill(); await child.WaitForExitAsync(); } }
            }
            if (rows.Count != 0) throw new InvalidDataException("内核拒绝的配置过多，请分批检查节点");
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        { throw new InvalidDataException("内核校验超时"); }
        finally { dir.Delete(true); }
    }
}
