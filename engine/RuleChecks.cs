using System;
using System.IO;

internal static class RuleChecks
{
    internal static void Run()
    {
        var exact = new UserRule("DOMAIN", "API.Example.COM", "MAIN").Normalize();
        var suffix = new UserRule("DOMAIN-SUFFIX", "Example.COM", "DIRECT").Normalize();
        var disabled = new UserRule("DOMAIN", "API.Example.COM", "REJECT", false).Normalize();

        if (exact.Value != "api.example.com" || suffix.Value != "example.com")
        {
            throw new InvalidOperationException("Normalize() must lowercase DOMAIN and DOMAIN-SUFFIX values.");
        }

        ExpectMatch([exact], "api.example.com", 0);
        ExpectMatch([exact], "v1.api.example.com", -1);
        ExpectMatch([suffix], "example.com", 0);
        ExpectMatch([suffix], "v1.api.example.com", 0);
        ExpectMatch([suffix], "notexample.com", -1);
        ExpectMatch([suffix], "example.com.invalid", -1);

        ExpectMatch([], "api.example.com", -1);
        ExpectMatch([disabled], "api.example.com", -1);
        ExpectMatch([disabled, suffix, exact], "api.example.com", 1);
        ExpectMatch([disabled, exact, suffix], "api.example.com", 1);
        ExpectMatch([exact, suffix], "www.example.com", 1);

        var ipv4 = new UserRule("IP-CIDR", "192.0.2.128/25", "DIRECT").Normalize();
        var ipv6 = new UserRule("IP-CIDR6", "2001:db8:0:0:8000::/65", "REJECT").Normalize();
        UserRule[] networks = [ipv4, ipv6];

        ExpectMatch(networks, "192.0.2.127", -1);
        ExpectMatch(networks, "192.0.2.128", 0);
        ExpectMatch(networks, "192.0.2.255", 0);
        ExpectMatch(networks, "192.0.3.0", -1);
        ExpectMatch(networks, "2001:db8:0:0:7fff:ffff:ffff:ffff", -1);
        ExpectMatch(networks, "2001:db8::8000:0:0:0", 1);
        ExpectMatch(networks, "2001:db8::ffff:ffff:ffff:ffff", 1);
        ExpectMatch(networks, "2001:db8:0:1::", -1);
        ExpectMatch(networks, "example.com", -1);

        ExpectInvalid(new UserRule("IP-CIDR", "192.0.2.0/33", "MAIN"));
        ExpectInvalid(new UserRule("IP-CIDR", "192.0.2.0/-1", "MAIN"));
        ExpectInvalid(new UserRule("IP-CIDR6", "2001:db8::/129", "MAIN"));
        ExpectInvalid(new UserRule("IP-CIDR6", "2001:db8::/-1", "MAIN"));
        ExpectInvalid(new UserRule("IP-CIDR", "192.0.2.0/mask", "MAIN"));
        ExpectInvalid(new UserRule("DOMAIN,DOMAIN-SUFFIX", "example.com", "MAIN"));
        ExpectInvalid(new UserRule("DOMAIN", "example.com,REJECT", "MAIN"));
        ExpectInvalid(new UserRule("DOMAIN", "example.com", "MAIN,REJECT"));
        ExpectInvalid(new UserRule("UNKNOWN", "example.com", "MAIN"));
        ExpectInvalid(new UserRule("DOMAIN", "example.com", "UNKNOWN"));
    }

    private static void ExpectMatch(UserRule[] rules, string host, int expected)
    {
        var actual = UserRule.Match(rules, host);
        if (actual != expected)
        {
            throw new InvalidOperationException(
                $"Match(\"{host}\", rules: [{string.Join<UserRule>("; ", rules)}]) returned {actual}; expected {expected}.");
        }
    }

    private static void ExpectInvalid(UserRule rule)
    {
        try
        {
            rule.Normalize();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException($"Normalize() should have thrown InvalidDataException for {rule}.");
    }
}
