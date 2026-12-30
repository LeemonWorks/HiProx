using Foundation;
using Security;
using System.Security.Cryptography;

namespace HiProx.PhaseOne;

internal static class MacProfile
{
    private static readonly MacKeychainKey ProfileKey = new("session-profile-key", "配置");

    internal static bool CanRetry => ProfileKey.CanRetry;
    internal static void Retry() => ProfileKey.Retry();

    internal static IProfileStore Open(string name = "profile.bin")
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Application Support", "HiProx Mac", name);
        return new EncryptedProfileStore(path, ProfileKey.Read, (name == "monitor-quality.bin" ? 48 : 64) * 1024 * 1024);
    }
}

internal sealed class MacKeychainKey(string account, string label)
{
    private const string Service = "com.leemonworks.hiprox.macos.phase1";
    private readonly object gate = new();
    private byte[]? sessionKey;
    private ProfileKeychainException? accessError;
    private bool retryCreate;

    internal byte[] Read(bool create)
    {
        lock (gate)
        {
            if (sessionKey is not null) return sessionKey.ToArray();
            if (accessError is not null) throw new ProfileKeychainException(accessError.Message, accessError);
            retryCreate = create;
            sessionKey = ReadKey(create);
            return sessionKey.ToArray();
        }
    }

    internal bool IsLoaded { get { lock (gate) return sessionKey is not null; } }

    internal bool CanRetry { get { lock (gate) return accessError is not null; } }

    internal void Retry()
    {
        lock (gate)
        {
            if (accessError is null) return;
            accessError = null;
            sessionKey = ReadKey(retryCreate);
        }
    }

    private byte[] ReadKey(bool create)
    {
        using var query = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = account };
        using var existing = SecKeyChain.QueryAsRecord(query, out var status);
        if (status == SecStatusCode.Success && existing?.ValueData is { Length: 32 } bytes)
            return bytes.ToArray();
        if (status != SecStatusCode.ItemNotFound)
            throw KeyError($"无法读取 HiProx {label}的钥匙串密钥（{status}）");
        if (!create) throw new IOException($"HiProx {label}的钥匙串密钥不存在");
        var key = RandomNumberGenerator.GetBytes(32);
        using var value = NSData.FromArray(key);
        using var record = new SecRecord(SecKind.GenericPassword) { Service = Service, Account = account, ValueData = value };
        var added = SecKeyChain.Add(record);
        if (added == SecStatusCode.Success) return key;
        CryptographicOperations.ZeroMemory(key);
        if (added == SecStatusCode.DuplicateItem) return ReadKey(false);
        throw KeyError($"无法将 HiProx {label}密钥保存到钥匙串（{added}）");
    }

    // Only a user action can clear a refusal and initiate another request.
    private ProfileKeychainException KeyError(string message) => accessError = new ProfileKeychainException(message);
}
