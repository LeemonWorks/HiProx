using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using HiProx.PhaseOne;

internal static class UpdateChecks
{
    internal static async Task Run()
    {
        var payload = new byte[400000];
        var digest = Convert.ToHexString(SHA256.HashData(payload));
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
            System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        JsonNode Asset(string version, int build, string platform)
        {
            var name = $"HiProx-macOS-{version}-build{build}-{platform}.dmg";
            return new JsonObject { ["name"] = name, ["size"] = payload.Length, ["digest"] = "sha256:" + digest,
                ["browser_download_url"] = "https://github.com/LeemonWorks/HiProx/releases/download/mac-test/" + name };
        }
        var releases = new JsonArray(new JsonObject { ["tag_name"] = "windows", ["assets"] = new JsonArray() },
            new JsonObject { ["tag_name"] = "mac-test", ["assets"] = new JsonArray(
                Asset("5.1.2", 7, arch), Asset("5.1.2", 9, arch), Asset("5.1.1", 12, arch),
                Asset("5.1.3", 1, arch == "arm64" ? "x64" : "arm64")) }).ToJsonString();
        using var vault = new TestVaultFiles(RandomNumberGenerator.GetBytes(32));
        var responses = Channel.CreateUnbounded<JsonNode>();
        int calls = 0;
        string? opened = null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var session = new DesktopSession("unused", new Uri("https://fixture.invalid"), new MemoryStore())
        {
            VaultFiles = vault,
            UpdateTransport = () => new FixtureTransport(request =>
            {
                if (++calls == 1) return new(HttpStatusCode.TooManyRequests);
                if (request.RequestUri!.Host == "api.github.com") return new(HttpStatusCode.OK) { Content = new StringContent(releases) };
                if (calls == 3) return new(HttpStatusCode.OK) { Content = new StreamContent(new BlockedStream()) };
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(calls == 4 ? [1, 2] : payload) };
            }),
            PrepareUpdate = (path, package) => package.Build == 9 && File.Exists(path) ? Task.CompletedTask : throw new Exception(),
            OpenOnExit = path => opened = path
        };
        session.Message += raw => responses.Writer.TryWrite(JsonNode.Parse(raw)!);
        Task Pick() => session.HandleAsync("""{"op":"appUpdatePick","generation":1}""");
        async Task<JsonNode> Until(string text)
        {
            while (true)
            {
                var value = await responses.Reader.ReadAsync(deadline.Token);
                if (value["updateStatus"]?.ToString().Contains(text) == true || value["kind"]?.ToString() == text) return value;
            }
        }
        await Pick();
        await Until("限流");
        await Pick();
        var found = await Until("发现新版本");
        if (found["updateVersion"]!.ToString() != "5.1.2 Build 9") throw new Exception("wrong package");
        await Pick();
        await session.HandleAsync("""{"op":"appUpdateCancel","generation":1}""");
        await Until("已取消");
        await Pick();
        await Until("校验失败");
        await Pick();
        await Until("100%");
        var offer = await Until("appUpdateOffer");
        await session.HandleAsync(new JsonObject { ["op"] = "appUpdateInstall", ["generation"] = 1,
            ["token"] = offer["token"]!.ToString() }.ToJsonString());
        if (opened == null || !File.Exists(opened) || !Directory.EnumerateFiles(vault.Root, "*-manual.bin").Any())
            throw new Exception("missing snapshot or download");
        File.Delete(opened);
        Directory.Delete(Path.GetDirectoryName(opened)!);
        Console.WriteLine("PASS: Mac build and architecture, rate limit, cancellation, corrupt DMG, retry, progress, confirmation and snapshot.");
    }

    private sealed class BlockedStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
    }
}
