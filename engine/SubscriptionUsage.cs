using System;
using System.Globalization;

internal static class SubscriptionUsage
{
    public static string Describe(string header) => Describe(header, out _, out _);

    public static string Describe(string header, out double? percent, out DateTimeOffset? expires)
    {
        percent = null;
        expires = null;
        if (string.IsNullOrWhiteSpace(header))
        {
            return string.Empty;
        }

        ulong? upload = null;
        ulong? download = null;
        ulong? total = null;
        DateTimeOffset? expiry = null;

        foreach (string part in header.Split(';'))
        {
            int separator = part.IndexOf('=');
            if (separator < 0)
            {
                continue;
            }

            string key = part[..separator].Trim();
            ReadOnlySpan<char> value = part.AsSpan(separator + 1).Trim();
            switch (key.ToLowerInvariant())
            {
                case "upload":
                    upload ??= ParseBytes(value);
                    break;
                case "download":
                    download ??= ParseBytes(value);
                    break;
                case "total":
                    total ??= ParseBytes(value);
                    break;
                case "expire":
                    expiry ??= ParseExpiry(value);
                    break;
            }
        }

        if (upload is null && download is null && total is null && expiry is null)
        {
            return string.Empty;
        }

        expires = expiry;
        string remaining = "未知";
        if (upload is ulong uploaded && download is ulong downloaded && total is ulong quota && quota>0)
        {
            // Subtract in steps so the sum of uploaded and downloaded bytes cannot overflow.
            ulong afterUpload = quota - Math.Min(quota, uploaded);
            ulong bytes = afterUpload - Math.Min(afterUpload, downloaded);
            percent = 100.0 * bytes / quota;
            const ulong bytesPerMiB = 1024UL * 1024;
            const ulong bytesPerGiB = bytesPerMiB * 1024;
            bool useGiB = bytes >= bytesPerGiB;
            decimal amount = (decimal)bytes / (useGiB ? bytesPerGiB : bytesPerMiB);
            string unit = useGiB ? "GiB" : "MiB";
            remaining = $"{amount.ToString("0.##", CultureInfo.InvariantCulture)} {unit}";
        }

        string date = expiry?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "未知";
        return $"剩余流量 {remaining} · 到期日（UTC） {date}";
    }

    #if QA_BUILD
    internal static void SelfTest()
    {
        AssertDescription(
            "剩余流量 1.5 GiB · 到期日（UTC） 2024-01-01",
            "Upload=268435456; download = 268435456; total=2147483648; expire=1704067200");
        AssertDescription(
            "剩余流量 0.5 MiB · 到期日（UTC） 未知",
            "upload=0; download=524288; total=1048576");
        AssertDescription(
            "剩余流量 未知 · 到期日（UTC） 未知",
            "download=0; total=1048576; expire=0");
        AssertDescription("剩余流量 未知 · 到期日（UTC） 未知", "upload=0");
        AssertDescription(
            "剩余流量 未知 · 到期日（UTC） 2024-01-01",
            "upload=-1; download=0; total=18446744073709551616; expire=1704067200");
        AssertDescription(
            "剩余流量 0 MiB · 到期日（UTC） 未知",
            "upload=18446744073709551615; download=1; total=1048576; expire=253402300800");
        AssertDescription(
            string.Empty,
            "upload=abc; download=-1; total=18446744073709551616; expire=9223372036854775808; invalid");
        AssertDescription(string.Empty, "unrelated=123; expire=-62135596801");
        AssertDescription(string.Empty, " ");
        Describe("total=100; upload=10; download=65; expire=1704067200",out var percent,out var expires);
        if(percent!=25 || expires?.ToUnixTimeSeconds()!=1704067200)throw new InvalidOperationException("usage values");
        Describe("total=0;expire=0",out percent,out expires);
        if(percent!=null||expires!=null)throw new InvalidOperationException("missing usage");

        static void AssertDescription(string expected, string header)
        {
            string actual = Describe(header);
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"SubscriptionUsage.Describe({header}) 应返回“{expected}”，实际返回“{actual}”。");
            }
        }
    }

    #endif
    private static ulong? ParseBytes(ReadOnlySpan<char> value)
    {
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong bytes)
            ? bytes
            : null;
    }

    private static DateTimeOffset? ParseExpiry(ReadOnlySpan<char> value)
    {
        const long minUnixSeconds = 1;
        const long maxUnixSeconds = 253402300799;
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seconds)
            || seconds < minUnixSeconds
            || seconds > maxUnixSeconds)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }
}
