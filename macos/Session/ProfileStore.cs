using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

internal sealed class ProfileKeychainException(string message, Exception? inner = null) : IOException(message, inner);

public interface IProfileStore
{
    JsonObject? Load();
    void Save(JsonObject profile);
}

public sealed class EncryptedProfileStore(string path, Func<bool, byte[]> getKey, int limit = 64 * 1024 * 1024) : IProfileStore
{
    private static readonly byte[] Header = "HIPROX-MAC-1"u8.ToArray();
    private const int NonceSize = 12, TagSize = 16;

    public JsonObject? Load()
    {
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        var offset = Header.Length + NonceSize + TagSize;
        if (file.Length < offset || file.Length > limit) throw new InvalidDataException("配置文件长度无效");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (!bytes.AsSpan(0, Header.Length).SequenceEqual(Header)) throw new InvalidDataException("配置版本无效");
        var plain = new byte[bytes.Length - offset];
        var key = getKey(false);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(bytes.AsSpan(Header.Length, NonceSize), bytes.AsSpan(offset),
                bytes.AsSpan(Header.Length + NonceSize, TagSize), plain, Header);
            return JsonNode.Parse(plain) as JsonObject ?? throw new InvalidDataException("配置结构无效");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void Save(JsonObject profile)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(parent);
        else Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var plain = Encoding.UTF8.GetBytes(profile.ToJsonString());
        var offset = Header.Length + NonceSize + TagSize;
        var temp = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".tmp");
        var key = Array.Empty<byte>();
        try
        {
            if (plain.Length > limit - offset) throw new InvalidDataException("配置超过可保存大小");
            key = getKey(!File.Exists(path));
            var bytes = new byte[plain.Length + offset];
            Header.CopyTo(bytes, 0);
            RandomNumberGenerator.Fill(bytes.AsSpan(Header.Length, NonceSize));
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(bytes.AsSpan(Header.Length, NonceSize), plain, bytes.AsSpan(offset),
                bytes.AsSpan(Header.Length + NonceSize, TagSize), Header);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temp, options))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
