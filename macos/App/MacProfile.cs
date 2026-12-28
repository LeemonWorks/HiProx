using Foundation;
using Security;
using System.Security.Cryptography;

namespace HiProx.PhaseOne;

internal static class MacProfile
{
    private const string Service = "com.leemonworks.hiprox.macos.phase1";
    private const string Account = "session-profile-key";

    internal static IProfileStore Open(string name = "profile.bin")
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "HiProx Mac", name);
        return new EncryptedProfileStore(path, Key, (name == "monitor-quality.bin" ? 48 : 64) * 1024 * 1024);
    }

    private static byte[] Key(bool create)
    {
        using var query = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = Account };
        using var existing = SecKeyChain.QueryAsRecord(query, out var status);
        if (status == SecStatusCode.Success && existing?.ValueData is { Length: 32 } bytes)
            return bytes.ToArray();
        if (status != SecStatusCode.ItemNotFound || !create)
            throw new IOException("无法读取 HiProx 配置的钥匙串密钥");
        var key = RandomNumberGenerator.GetBytes(32);
        using var value = NSData.FromArray(key);
        using var record = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = Account, ValueData = value };
        var added = SecKeyChain.Add(record);
        if (added == SecStatusCode.Success) return key;
        CryptographicOperations.ZeroMemory(key);
        if (added == SecStatusCode.DuplicateItem) return Key(false);
        throw new IOException("无法将 HiProx 配置密钥保存到钥匙串");
    }
}
