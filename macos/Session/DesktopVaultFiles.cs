using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

// What the vault needs from the host: a user-only folder, native dialogs and file IO.
// The packaged app supplies MacVaultFiles; headless fixtures supply a temporary folder.
public interface IVaultFiles
{
    string Root { get; }
    string? ChooseSave(string suggestedName);
    string? ChooseOpen(string title);
    JsonObject? ReadProfile(string path);
    JsonObject? ReadProfileForStatus(string path) => ReadProfile(path);
    void RetryKeychainAccess() { }
    bool CanSaveSnapshotWithoutPrompt => true;
    void WriteProfile(string path, JsonObject profile);
    byte[] ReadFile(string path);
    void WriteFile(string path, byte[] bytes);
}

internal sealed record VaultSnapshot(string Id, DateTime Time, string Kind);

// Local snapshots and vault settings. Both are single profile documents in the vault folder,
// so the host store encrypts them exactly like the live profile.
internal sealed class VaultSnapshots(IVaultFiles files)
{
    private const string OptionFile = "vault-options.bin";
    private static readonly Regex SnapshotName = new(
        @"\A(?<time>\d{17})-[0-9a-f]{32}-(?<kind>apply|sources|rules|routing|settings|manual|update|restore)\.bin\z",
        RegexOptions.CultureInvariant);
    private VaultSnapshot[]? cache;
    private string? lastAutomaticHash, lastAutomaticName, newest;

    internal string Root => files.Root;

    internal VaultSnapshot[] List()
    {
        if (cache is not null) return cache;
        if (!Directory.Exists(files.Root)) return cache = [];
        var rows = new List<VaultSnapshot>();
        foreach (var path in Directory.EnumerateFiles(files.Root, "*.bin"))
        {
            var id = Path.GetFileName(path);
            var match = SnapshotName.Match(id);
            if (match.Success && DateTime.TryParseExact(match.Groups["time"].Value, "yyyyMMddHHmmssfff",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
                rows.Add(new VaultSnapshot(id, time, match.Groups["kind"].Value));
        }
        return cache = rows.OrderByDescending(row => row.Time).ThenByDescending(row => row.Id, StringComparer.Ordinal).ToArray();
    }

    internal void Invalidate() => cache = null;

    internal string Save(JsonObject profile, string kind)
    {
        var bytes = VaultCodec.Serialize(profile);
        string hash;
        try { hash = Convert.ToHexString(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        var automatic = kind is not ("manual" or "restore" or "update");
        if (automatic && lastAutomaticHash == hash && lastAutomaticName != null &&
            List().FirstOrDefault()?.Id == lastAutomaticName && File.Exists(Path.Combine(files.Root, lastAutomaticName)))
            return lastAutomaticName;
        var name = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N") +
            "-" + kind + ".bin";
        files.WriteProfile(Path.Combine(files.Root, name), profile);
        newest = name;
        lastAutomaticHash = automatic ? hash : null;
        lastAutomaticName = automatic ? name : null;
        Invalidate();
        return name;
    }

    internal JsonObject Read(string id)
    {
        if (!SnapshotName.IsMatch(id) || !List().Any(row => row.Id == id)) throw new VaultProblem("快照不存在或已清理");
        return files.ReadProfile(Path.Combine(files.Root, id)) ?? throw new VaultProblem("快照内容无法读取");
    }

    // Keeps the newest entries; a locked entry only reports failure instead of stopping the pass.
    internal bool Prune(int keep)
    {
        var success = true;
        foreach (var row in List().OrderByDescending(row => row.Id == newest).Skip(Math.Max(keep, 0)))
        {
            try { File.Delete(Path.Combine(files.Root, row.Id)); }
            catch (IOException) { success = false; }
            catch (UnauthorizedAccessException) { success = false; }
        }
        Invalidate();
        return success;
    }

    internal (int Keep, bool Automatic, bool WebDav) Options(bool allowPrompt = true)
    {
        var path = Path.Combine(files.Root, OptionFile);
        var saved = allowPrompt ? files.ReadProfile(path) : files.ReadProfileForStatus(path);
        if (saved is null) return (10, true, false);
        var keep = saved["keep"] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 10;
        if (keep is < 1 or > 50) throw new VaultProblem("保险库设置无效");
        return (keep, Flag(saved, "automatic"), Flag(saved, "webDav"));
    }

    internal void SaveOptions(int keep, bool automatic, bool webDav)
    {
        if (keep is < 1 or > 50) throw new VaultProblem("快照保留数量必须为 1–50");
        files.WriteProfile(Path.Combine(files.Root, OptionFile),
            new JsonObject { ["keep"] = keep, ["automatic"] = automatic, ["webDav"] = webDav });
    }

    private static bool Flag(JsonObject saved, string key) =>
        saved[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
}
