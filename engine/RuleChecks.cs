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

        var keyword = new UserRule("DOMAIN-KEYWORD", " EXAMPLE ", "REJECT").Normalize();
        var process = new UserRule("PROCESS-NAME", " Test App.EXE ", "DIRECT").Normalize();
        Require(keyword.Compile() == "DOMAIN-KEYWORD,example,REJECT", "canonical keyword");
        Require(process.Compile() == "PROCESS-NAME,Test App.EXE,DIRECT", "process basename with spaces");
        ExpectMatch([keyword], "API.NOTEXAMPLE.org.", 0);
        ExpectMatch([keyword with { Value = "192" }], "192.0.2.5", -1);
        ExpectMatch([process], "example.com", -1);
        Require(UserRule.Match([process], "", "test app.exe") == 0, "process-only match ignores case");
        Require(UserRule.Match([keyword, process], "example.org", "TEST APP.EXE") == 0, "first matching rule wins");
        Require(UserRule.Match([process, keyword], "example.org", "other.exe") == 1, "process mismatch falls through");
        ExpectInvalid(process with { Value = @"C:\Apps\Test App.exe" });
        ExpectInvalid(process with { Value = "*.exe" });
        ExpectInvalid(keyword with { Value = "example.*" });
        ExpectInvalid(keyword with { Value = "https://example" });

        var remote = new RemoteRuleSet(Guid.NewGuid(), "fixture", "https://example.test/rules.yaml", "REJECT", true,
            DateTimeOffset.UtcNow, [keyword, new("DOMAIN", "api.example.com", "REJECT")]);
        var pref = new Pref { Rules = [process, exact], RemoteRuleSets = [remote] };
        RemoteRules.Validate(pref.RemoteRuleSets);
        Require(JsonSerializer.Deserialize<Pref>("{}").RemoteRuleSets.Count == 0, "old settings start with no remote sets");
        var copy = pref.Copy();
        Require(copy.RemoteRuleSets.Single().Rules.SequenceEqual(remote.Rules), "cached rules survive settings serialization");
        Require(Engine.BuildRules(pref).Skip(Engine.Lan.Length).Take(5).SequenceEqual([
            process.Compile(), exact.Compile(), keyword.Compile(), remote.Rules[1].Compile(), "DOMAIN-SUFFIX,cn,DIRECT"
        ]), "local, remote and built-in rule compilation order");
        Require(UserRule.Policy(pref, "shop.example.com") == "REJECT", "policy includes remote rules");
        var preview = UserRule.Preview(pref, "shop.example.com", "test app.exe");
        Require(preview.Result.Contains("第 1 条 · 直连") && preview.Conflict.Contains("远程规则集「fixture」"),
            "preview links process winner and remote conflict");
        Require(UserRule.Preview(pref, "127.0.0.1", "test app.exe").Result.Contains("优先直连"), "LAN precedes process rules");
        Require(UserRule.Warnings([keyword, suffix]).Any(s => s.Contains("完全覆盖")), "keyword covers domain suffix");
        Require(UserRule.Warnings([suffix, keyword]).Length == 0, "suffix cannot cover a keyword");
        Require(UserRule.Warnings([exact], [remote]).Any(s => s.Contains("fixture")), "local and remote identical targets conflict");
        Require(UserRule.Warnings([exact], [remote with { Enabled = false }]).Length == 0, "disabled sets do not conflict");
        copy.Global = true;
        Require(Engine.BuildRules(copy).Count == Engine.Lan.Length + 1, "global pauses local and remote rules");
        CheckRemoteRules().GetAwaiter().GetResult();
    }

    private static async Task CheckRemoteRules()
    {
        const string url = "https://example.test/rules.yaml";
        const string yaml = "# classical\npayload:\n  - 'DOMAIN-SUFFIX,Example.com'\n  - IP-CIDR,192.0.2.0/24,no-resolve";
        const string text = "# text list\nDOMAIN-KEYWORD,new\nPROCESS-NAME,Test App.exe";
        var truncated = new StringContent(text);
        truncated.Headers.ContentLength = text.Length + 1;
        var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
        redirect.Headers.Location = new Uri("http://example.test/redirect");
        using var handler = new RemoteFixture(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(yaml) },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("DOMAIN,valid.test\nMATCH,MAIN") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) },
            redirect,
            new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StringContent(text) },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekableBody(new byte[512 * 1024 + 1])) },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = truncated },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xff, 0xff]) }
        );
        using var client = new HttpClient(handler);
        var add = JsonSerializer.SerializeToElement(new { command = "add", name = "fixture", url, action = "DIRECT" });
        var sets = await RemoteRules.ChangeAsync([], add, client).ConfigureAwait(false);
        var old = sets.Single();
        Require(old.Enabled && old.Rules.Select(r => r.Value).SequenceEqual(["example.com", "192.0.2.0/24"]),
            "YAML download validated and normalized");
        var update = JsonSerializer.SerializeToElement(new { command = "update", id = old.Id });
        await ExpectInvalidAsync(() => RemoteRules.ChangeAsync(sets, update, client)).ConfigureAwait(false);
        Require(sets.Single() == old, "invalid update leaves the entire previous cache intact");
        var disable = JsonSerializer.SerializeToElement(new { command = "enable", id = old.Id, enabled = false });
        var disabled = await RemoteRules.ChangeAsync(sets, disable, client).ConfigureAwait(false);
        var refreshed = await RemoteRules.ChangeAsync(disabled, update, client).ConfigureAwait(false);
        var current = refreshed.Single();
        Require(!current.Enabled && current.Id == old.Id && current.Rules[0].Value == "new" && disabled.Single().Rules[0].Value == "example.com",
            "successful update replaces cache without enabling a disabled set");
        var remove = JsonSerializer.SerializeToElement(new { command = "remove", id = old.Id });
        Require((await RemoteRules.ChangeAsync(refreshed, remove, client).ConfigureAwait(false)).Count == 0,
            "removal discards the cache in the candidate only");
        for (int i = 0; i < 5; i++)
            await ExpectInvalidAsync(() => RemoteRules.ChangeAsync(sets, update, client)).ConfigureAwait(false);
        foreach (string invalid in new[] { "http://example.test/rules", "https://u:p@example.test/rules", "https://example.test/rules#fragment" })
            await ExpectInvalidAsync(() => RemoteRules.ChangeAsync([], JsonSerializer.SerializeToElement(
                new { command = "add", name = "fixture", url = invalid, action = "DIRECT" }), client)).ConfigureAwait(false);
        Require(handler.Requests == 8, "no network request for invalid URLs or local metadata changes");
    }

    private static async Task ExpectInvalidAsync(Func<Task> action)
    {
        try { await action().ConfigureAwait(false); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Expected the remote operation to reject invalid input.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class RemoteFixture(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> pending = new(responses);
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri?.Scheme == "https", "rule download must use HTTPS");
            Requests++;
            return Task.FromResult(pending.Dequeue());
        }
    }

    private sealed class NonSeekableBody(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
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
