using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using HiProx.PhaseOne;

// Isolated fixture for the vault pieces that do not need a running session:
// the portable backup codec and the local snapshot/settings store.
static class Program
{
    private static int failures;
    private static int checks;

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var root = Path.Combine(Path.GetTempPath(), "hiprox-vault-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            Codec();
            Passwords();
            Profiles();
            Snapshots(root);
            Settings(root);
            Console.WriteLine(failures == 0
                ? "PASS mac vault smoke (" + checks + " checks)"
                : "FAIL mac vault smoke (" + failures + " of " + checks + " checks)");
            return failures == 0 ? 0 : 1;
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    private static void Codec()
    {
        var profile = Profile("""
            {"version":1,"sources":[{"key":"k1","name":"订阅","url":"https://example.com/a","percent":88.5}],
             "lines":[{"id":"M1","config":{"name":"M1","port":443,"force":true,"bytes":[1,2,3]}}],"theme":"dark"}
            """);
        var json = VaultCodec.Serialize(profile);

        var packed = VaultCodec.Encrypt(json, "correct horse 12");
        Check("codec: magic header", Encoding.ASCII.GetString(packed, 0, 12) == "LEEMONVAULT" + (char)1, packed.Length.ToString());
        Check("codec: envelope length", packed.Length == 12 + 16 + 12 + json.Length + 16, packed.Length.ToString());
        var unpacked = VaultCodec.Decrypt(packed, "correct horse 12");
        Check("codec: round trip", Encoding.UTF8.GetString(unpacked) == Encoding.UTF8.GetString(json));
        Check("codec: parsed round trip", JsonNode.Parse(unpacked)!.ToJsonString() == profile.ToJsonString());
        Check("codec: fresh salt and nonce",
            !VaultCodec.Encrypt(json, "correct horse 12").AsSpan(12, 28).SequenceEqual(packed.AsSpan(12, 28)));
        RejectCrypto("codec: wrong password", () => VaultCodec.Decrypt(packed, "wrong password 12"));
        Reject("codec: truncated envelope", () => VaultCodec.Decrypt(packed.AsSpan(0, 20).ToArray(), "correct horse 12"),
            "备份格式或版本不受支持");
        var foreign = packed.ToArray();
        foreign[0] = (byte)'X';
        Reject("codec: foreign header", () => VaultCodec.Decrypt(foreign, "correct horse 12"), "备份格式或版本不受支持");
        var corrupt = packed.ToArray();
        corrupt[^1] ^= 0xFF;
        RejectCrypto("codec: corrupted tag", () => VaultCodec.Decrypt(corrupt, "correct horse 12"));
        Check("codec: dependency free size limit", VaultCodec.Limit == 32 * 1024 * 1024 && VaultCodec.FileLimit == VaultCodec.Limit + 4096);
    }

    private static void Passwords()
    {
        Check("password: create", VaultCodec.Password(Json("""{"password":"correct horse 12","confirmation":"correct horse 12"}"""), true) == "correct horse 12");
        Check("password: import without confirmation", VaultCodec.Password(Json("""{"password":"short"}"""), false) == "short");
        Check("password: spaces preserved", VaultCodec.Password(Json("""{"password":"  twelve chars "}"""), false) == "  twelve chars ");
        Reject("password: too short", () => VaultCodec.Password(Json("""{"password":"eleven char","confirmation":"eleven char"}"""), true), "至少 12 个字符");
        Reject("password: mismatch", () => VaultCodec.Password(Json("""{"password":"correct horse 12","confirmation":"correct horse 13"}"""), true), "两次输入的加密密码不一致");
        Reject("password: empty", () => VaultCodec.Password(Json("""{"password":""}"""), false), "请输入备份的加密密码");
        Reject("password: blank", () => VaultCodec.Password(Json("""{"password":"   "}"""), false), "请输入备份的加密密码");
        Reject("password: missing", () => VaultCodec.Password(Json("{}"), false), "操作参数无效");
        Reject("password: number", () => VaultCodec.Password(Json("""{"password":1234}"""), false), "操作参数无效");
        Reject("password: over 256", () => VaultCodec.Password(Json("{\"password\":\"" + new string('a', 257) + "\"}"), false), "操作参数无效");
    }

    private static void Profiles()
    {
        var text = VaultCodec.ReadProfile(VaultCodec.Serialize(new JsonObject { ["name"] = "订阅", ["n"] = 1.5 }));
        Check("profile: unicode round trip", text["name"]!.GetValue<string>() == "订阅" && text["n"]!.GetValue<double>() == 1.5);
        Check("profile: stable digest",
            VaultCodec.Serialize(new JsonObject { ["a"] = 1, ["b"] = "x" }).SequenceEqual(VaultCodec.Serialize(new JsonObject { ["a"] = 1, ["b"] = "x" })));
        Reject("profile: duplicate members", () => VaultCodec.ReadProfile(Utf8("""{"version":1,"version":2}""")), "备份包含重复字段");
        Reject("profile: nested duplicate", () => VaultCodec.ReadProfile(Utf8("""{"sources":[{"a":1,"a":2}]}""")), "备份包含重复字段");
        Reject("profile: array root", () => VaultCodec.ReadProfile(Utf8("[1,2]")), "备份结构无效");
        Reject("profile: empty", () => VaultCodec.ReadProfile([]), "配置为空或超出大小限制");
        Reject("profile: broken json", () => VaultCodec.ReadProfile(Utf8("""{"version":""")), "备份数据格式无效");
        Reject("profile: nesting over 24", () => VaultCodec.ReadProfile(Utf8(new string('[', 30) + new string(']', 30))), "备份数据格式无效");
    }

    private static void Snapshots(string root)
    {
        var files = new FakeVaultFiles(Path.Combine(root, "vault"));
        var store = new VaultSnapshots(files);
        Check("snapshots: empty folder", store.List().Length == 0);

        var first = store.Save(Profile("""{"version":1,"sources":[],"lines":[],"theme":"dark"}"""), "manual");
        Check("snapshots: name shape", first.EndsWith("-manual.bin", StringComparison.Ordinal) && first.Length == 61, first);
        Check("snapshots: listed", store.List().Length == 1 && store.List()[0].Id == first);
        Check("snapshots: kind and utc time", store.List()[0].Kind == "manual" && store.List()[0].Time.Kind == DateTimeKind.Utc);

        Thread.Sleep(20);
        var second = store.Save(Profile("""{"version":1,"sources":[],"lines":[],"theme":"light"}"""), "restore");
        Check("snapshots: newest first", store.List().Length == 2 && store.List()[0].Id == second && store.List()[1].Id == first);
        Check("snapshots: read back", store.Read(second)["theme"]!.GetValue<string>() == "light");
        Reject("snapshots: unknown id",
            () => store.Read("20240101000000000-0123456789abcdef0123456789abcdef-manual.bin"), "快照不存在或已清理");
        Reject("snapshots: traversal rejected", () => store.Read("../profile.bin"), "快照不存在或已清理");
        Reject("snapshots: bad kind rejected", () => store.Read("20240101000000000-0123456789abcdef0123456789abcdef-notes.bin"), "快照不存在或已清理");

        File.WriteAllText(Path.Combine(files.Root, "notes.bin"), "{}");
        store.Invalidate();
        Check("snapshots: unrelated files skipped", store.List().All(row => row.Id != "notes.bin"));
        store.SaveOptions(10, true, false);
        store.Invalidate();
        Check("snapshots: settings file skipped", store.List().All(row => row.Id != "vault-options.bin"));

        Check("snapshots: prune keeps newest", store.Prune(1) && store.List().Length == 1 && store.List()[0].Id == second);
        Check("snapshots: prune clears snapshots", store.Prune(0) && store.List().Length == 0);

        var locked = store.Save(Profile("""{"version":1,"sources":[]}"""), "apply");
        if (OperatingSystem.IsWindows())
        {
            using var hold = new FileStream(Path.Combine(files.Root, locked), FileMode.Open, FileAccess.Read, FileShare.None);
            Check("snapshots: prune reports a locked file", !store.Prune(0) && store.List().Length == 1);
        }
    }

    private static void Settings(string root)
    {
        var files = new FakeVaultFiles(Path.Combine(root, "settings"));
        var store = new VaultSnapshots(files);
        Check("settings: defaults", store.Options() == (10, true, false));
        store.SaveOptions(5, false, true);
        Check("settings: saved", store.Options() == (5, false, true));
        Reject("settings: keep too small", () => store.SaveOptions(0, true, false), "快照保留数量必须为 1–50");
        Reject("settings: keep too large", () => store.SaveOptions(51, true, false), "快照保留数量必须为 1–50");
        files.WriteProfile(Path.Combine(files.Root, "vault-options.bin"), Profile("""{"keep":99,"automatic":true,"webDav":false}"""));
        Reject("settings: invalid file rejected", () => store.Options(), "保险库设置无效");
        File.Delete(Path.Combine(files.Root, "vault-options.bin"));
        Check("settings: defaults after delete", store.Options() == (10, true, false));
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonObject Profile(string text) => JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException(text);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static void Check(string name, bool condition, string detail = "")
    {
        checks++;
        if (condition) return;
        failures++;
        Console.WriteLine("FAIL " + name + (detail.Length == 0 ? "" : " · " + detail));
    }

    private static void Reject(string name, Action action, string expected)
    {
        try
        {
            action();
            Check(name + " (no failure)", false);
        }
        catch (VaultProblem error) { Check(name, error.Message.Contains(expected, StringComparison.Ordinal), error.Message); }
        catch (Exception error) { Check(name + " (unexpected " + error.GetType().Name + ")", false, error.Message); }
    }

    private static void RejectCrypto(string name, Action action)
    {
        try
        {
            action();
            Check(name + " (no failure)", false);
        }
        catch (CryptographicException) { Check(name, true); }
        catch (Exception error) { Check(name + " (unexpected " + error.GetType().Name + ")", false, error.Message); }
    }
}

internal sealed class FakeVaultFiles(string root) : IVaultFiles
{
    public string Root { get; } = root;

    public string? ChooseSave(string suggestedName) => null;

    public string? ChooseOpen(string title) => null;

    public JsonObject? ReadProfile(string path) =>
        File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;

    public void WriteProfile(string path, JsonObject profile)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(path, profile.ToJsonString());
    }

    public byte[] ReadFile(string path) => File.ReadAllBytes(path);

    public void WriteFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, bytes);
    }
}
