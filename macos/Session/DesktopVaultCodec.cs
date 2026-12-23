using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

// Raised for anything the user can act on: the message is shown as-is by the session.
internal sealed class VaultProblem(string message) : Exception(message);

// Portable backup format: PBKDF2-SHA256 over a 16 byte salt, then AES-256-GCM around one UTF-8 profile.
// Header layout matches the Windows vault so the same password protects both platforms.
internal static class VaultCodec
{
    internal const int Limit = 32 * 1024 * 1024, FileLimit = Limit + 4096;
    private const int Rounds = 600_000, SaltSize = 16, NonceSize = 12, TagSize = 16;
    private static ReadOnlySpan<byte> Magic => "LEEMONVAULT\x01"u8;

    internal static byte[] Encrypt(byte[] json, string password)
    {
        var header = Magic.Length + SaltSize + NonceSize;
        var bytes = new byte[header + json.Length + TagSize];
        Magic.CopyTo(bytes);
        var salt = bytes.AsSpan(Magic.Length, SaltSize);
        var nonce = bytes.AsSpan(Magic.Length + SaltSize, NonceSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, salt, key, Rounds, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, json, bytes.AsSpan(header, json.Length), bytes.AsSpan(header + json.Length, TagSize),
                bytes.AsSpan(0, header));
            return bytes;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static byte[] Decrypt(byte[] bytes, string password)
    {
        var header = Magic.Length + SaltSize + NonceSize;
        var length = bytes.Length - header - TagSize;
        if (length <= 0 || length > Limit || !bytes.AsSpan().StartsWith(Magic))
            throw new VaultProblem("备份格式或版本不受支持");
        var json = new byte[length];
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password, bytes.AsSpan(Magic.Length, SaltSize), key, Rounds, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(bytes.AsSpan(Magic.Length + SaltSize, NonceSize), bytes.AsSpan(header, length),
                bytes.AsSpan(header + length, TagSize), json, bytes.AsSpan(0, header));
            return json;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(json);
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static byte[] Serialize(JsonObject profile)
    {
        var json = Encoding.UTF8.GetBytes(profile.ToJsonString());
        if (json.Length <= Limit) return json;
        CryptographicOperations.ZeroMemory(json);
        throw new VaultProblem("配置超过 32 MiB 备份上限");
    }

    // Rejects duplicate members and excessive nesting before any value is trusted.
    internal static JsonObject ReadProfile(byte[] json)
    {
        if (json.Length <= 0 || json.Length > Limit) throw new VaultProblem("配置为空或超出大小限制");
        try
        {
            using (var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 24 }))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new VaultProblem("备份结构无效");
                CheckMembers(document.RootElement);
            }
            using var stream = new MemoryStream(json, writable: false);
            return JsonNode.Parse(stream) as JsonObject ?? throw new VaultProblem("备份结构无效");
        }
        catch (JsonException) { throw new VaultProblem("备份数据格式无效"); }
    }

    private static void CheckMembers(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new VaultProblem("备份包含重复字段");
                CheckMembers(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) CheckMembers(item);
    }

    internal static string Text(JsonElement message, string field, int max)
    {
        if (message.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { } text && text.Length <= max) return text;
        throw new VaultProblem("操作参数无效");
    }

    internal static string Password(JsonElement message, bool creating)
    {
        var password = Text(message, "password", 256);
        if (string.IsNullOrWhiteSpace(password) || password.Contains('\0') || (creating && password.Length < 12))
            throw new VaultProblem(creating ? "加密密码至少 12 个字符" : "请输入备份的加密密码");
        if (creating && password != Text(message, "confirmation", 256))
            throw new VaultProblem("两次输入的加密密码不一致");
        return password;
    }
}
