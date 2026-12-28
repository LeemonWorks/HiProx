using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using HiProx.PhaseOne;

static class Rules
{
    static int failures;

    static readonly MacUserRule Suffix = new("DOMAIN-SUFFIX", "example.com", "DIRECT");
    static readonly MacUserRule Exact = new("DOMAIN", "api.example.com", "MAIN");
    static readonly MacUserRule Keyword = new("DOMAIN-KEYWORD", "new", "REJECT");
    static readonly MacUserRule App = new("PROCESS-NAME", "Google Chrome", "DIRECT");

    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Wire();
        Compile();
        Preview();
        Warnings();
        Console.WriteLine(failures == 0 ? "PASS mac rule engine smoke" : "FAIL mac rule engine smoke (" + failures + ")");
        return failures == 0 ? 0 : 1;
    }

    static void Wire()
    {
        var envelope = MacRuleEngine.Read(Json("""
            {"rules":[
              {"Type":"DOMAIN","Value":"API.Example.COM.","Action":"MAIN"},
              {"Type":"PROCESS-NAME","Value":" Google Chrome ","Action":"DIRECT","Enabled":false},
              {"Type":"IP-CIDR","Value":"192.0.2.128/25","Action":"REJECT"},
              {"Type":"IP-CIDR6","Value":"2001:db8:0:0:8000::/65","Action":"DIRECT"},
              {"Type":"DOMAIN-KEYWORD","Value":" API ","Action":"MAIN"}]}
            """));
        Check("read: envelope accepted", envelope.Count == 5, "count=" + envelope.Count);
        Check("read: domain lowered and trailing dot trimmed", envelope[0].Value == "api.example.com", envelope[0].Value);
        Check("read: mac app name without .exe", envelope[1].Value == "Google Chrome" && envelope[1].Action == "DIRECT" && !envelope[1].Enabled, envelope[1].Value);
        Check("read: ipv4 cidr canonical", envelope[2].Value == "192.0.2.128/25", envelope[2].Value);
        Check("read: ipv6 cidr canonical", envelope[3].Value == "2001:db8:0:0:8000::/65", envelope[3].Value);
        Check("read: keyword lowered", envelope[4].Value == "api", envelope[4].Value);
        Check("read: bare array accepted", MacRuleEngine.Read(Json("""[{"Type":"DOMAIN","Value":"example.com","Action":"DIRECT"}]""")).Single().Value == "example.com");
        Check("read: empty list", MacRuleEngine.Read(Json("""{"rules":[]}""")).Count == 0);
        Check("read: default enabled", MacRuleEngine.Read(Json("""{"rules":[{"Type":"DOMAIN","Value":"example.com","Action":"DIRECT"}]}""")).Single().Enabled);

        Reject("read: missing rules", """{"other":[]}""", "缺少规则");
        Reject("read: null rules", """{"rules":null}""", "缺少规则");
        Reject("read: unknown type", """{"rules":[{"Type":"GEOIP","Value":"CN","Action":"DIRECT"}]}""", "不支持的规则类型");
        Reject("read: unknown action", """{"rules":[{"Type":"DOMAIN","Value":"example.com","Action":"MAIN,REJECT"}]}""", "不支持的分流动作");
        Reject("read: comma in value", """{"rules":[{"Type":"DOMAIN","Value":"example.com,REJECT","Action":"MAIN"}]}""", "不能包含逗号或空格");
        Reject("read: wildcard domain", """{"rules":[{"Type":"DOMAIN-SUFFIX","Value":"*.example.com","Action":"MAIN"}]}""", "请输入纯域名");
        Reject("read: url instead of domain", """{"rules":[{"Type":"DOMAIN","Value":"http://example.com/x","Action":"MAIN"}]}""", "请输入纯域名");
        Reject("read: keyword wildcard", """{"rules":[{"Type":"DOMAIN-KEYWORD","Value":"example.*","Action":"MAIN"}]}""", "域名关键词");
        Reject("read: ipv4 inside ipv6 rule", """{"rules":[{"Type":"IP-CIDR6","Value":"192.0.2.0/24","Action":"DIRECT"}]}""", "请输入 IPv6 地址");
        Reject("read: host bits set", """{"rules":[{"Type":"IP-CIDR","Value":"192.0.2.5/24","Action":"DIRECT"}]}""", "网络起始地址");
        Reject("read: prefix out of range", """{"rules":[{"Type":"IP-CIDR","Value":"192.0.2.0/33","Action":"DIRECT"}]}""", "网络起始地址");
        Reject("read: process path", """{"rules":[{"Type":"PROCESS-NAME","Value":"/Applications/Google Chrome.app","Action":"DIRECT"}]}""", "请输入应用名称");
        Reject("read: process with backslash", """{"rules":[{"Type":"PROCESS-NAME","Value":"C:\\Apps\\Chrome","Action":"DIRECT"}]}""", "请输入应用名称");
        Reject("read: process with comma", """{"rules":[{"Type":"PROCESS-NAME","Value":"Chrome,exe","Action":"DIRECT"}]}""", "请输入应用名称");
        Reject("read: process with newline", """{"rules":[{"Type":"PROCESS-NAME","Value":"Chrome\nexe","Action":"DIRECT"}]}""", "请输入应用名称");
        Reject("read: enabled not boolean", """{"rules":[{"Type":"DOMAIN","Value":"example.com","Action":"MAIN","Enabled":"yes"}]}""", "启用状态无效");
        Reject("read: second row is numbered", """{"rules":[{"Type":"DOMAIN","Value":"ok.test","Action":"MAIN"},{"Type":"DOMAIN","Value":"bad value","Action":"MAIN"}]}""", "第 2 条 · ");

        var json = MacRuleEngine.Write([Suffix, Exact, new MacUserRule("PROCESS-NAME", "Google Chrome", "DIRECT", false)]).ToJsonString();
        Check("write: wire casing", json == """[{"Type":"DOMAIN-SUFFIX","Value":"example.com","Action":"DIRECT","Enabled":true},{"Type":"DOMAIN","Value":"api.example.com","Action":"MAIN","Enabled":true},{"Type":"PROCESS-NAME","Value":"Google Chrome","Action":"DIRECT","Enabled":false}]""", json);
        Check("write: read round trip", MacRuleEngine.Read(Json(json)).SequenceEqual([Suffix, Exact, new MacUserRule("PROCESS-NAME", "Google Chrome", "DIRECT", false)]), json);
        Check("write: raw values stay editable", MacRuleEngine.Write([new MacUserRule("DOMAIN", " Example.COM ", "DIRECT")]).ToJsonString().Contains("\"Example.COM\"", StringComparison.Ordinal));
        IEnumerable<MacUserRule>? missing = null;
        Check("write: missing list", MacRuleEngine.Write(missing!).Count == 0);
    }

    static void Compile()
    {
        var rules = MacRuleEngine.Compile([Suffix, Exact], [Keyword], MacRuleEngine.RuleMode, "HiProx-Session");
        var defaults = MacRuleEngine.Compile([], [], MacRuleEngine.RuleMode, geoIp: true);
        Check("compile: no Google override without region", !defaults.Any(rule => rule.StartsWith("DOMAIN-SUFFIX,google.com,")) &&
            defaults[^2] == "GEOIP,CN,DIRECT" && defaults.Contains("DOMAIN-SUFFIX,claude.ai,HiProx-Session"));
        Check("compile: local LAN first", rules.Take(8).SequenceEqual([
            "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve", "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
            "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve", "IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
            "IP-CIDR,169.254.0.0/16,DIRECT,no-resolve", "IP-CIDR6,::1/128,DIRECT,no-resolve",
            "IP-CIDR6,fc00::/7,DIRECT,no-resolve", "IP-CIDR6,fe80::/10,DIRECT,no-resolve"]), string.Join(" | ", rules.Take(8)));
        Check("compile: custom then remote", rules.Skip(8).Take(3).SequenceEqual([
            "DOMAIN-SUFFIX,example.com,DIRECT", "DOMAIN,api.example.com,HiProx-Session", "DOMAIN-KEYWORD,new,REJECT"]),
            string.Join(" | ", rules.Skip(8).Take(3)));
        Check("compile: china then service built-ins", rules[11] == "DOMAIN-SUFFIX,cn,DIRECT" && rules[12] == "DOMAIN-SUFFIX,google.com,HiProx-Session" && rules[22] == "DOMAIN-SUFFIX,claude.ai,HiProx-Session",
            rules[11] + " | " + rules[12] + " | " + rules[22]);
        Check("compile: final fallback", rules.Length == 25 && rules[^1] == "MATCH,HiProx-Session", rules.Length + " / " + rules[^1]);
        Check("compile: no GEOIP dependency", !rules.Any(rule => rule.StartsWith("GEOIP", StringComparison.Ordinal)));
        var global = MacRuleEngine.Compile([Suffix, Exact], [Keyword], "Global");
        Check("compile: global keeps LAN and fallback only", global.Length == 9 && global[^1] == "MATCH,HiProx-Session" && !global.Any(rule => rule.Contains("example.com", StringComparison.Ordinal) || rule.EndsWith(",cn,DIRECT", StringComparison.Ordinal)),
            string.Join(" | ", global));
        var direct = MacRuleEngine.Compile([Suffix, Exact], [Keyword], MacRuleEngine.DirectMode);
        Check("compile: direct fallback", direct.Length == 9 && direct[^1] == "MATCH,DIRECT" && !direct.Any(rule => rule.EndsWith(",HiProx-Session", StringComparison.Ordinal)),
            string.Join(" | ", direct));
        Check("compile: disabled rules skipped", MacRuleEngine.Compile([new MacUserRule("DOMAIN", "skip.test", "MAIN", false)], [], "rule").SequenceEqual(MacRuleEngine.Compile([], [], "rule")));
        Check("compile: ip rule keeps no-resolve", MacRuleEngine.Compile([new MacUserRule("IP-CIDR", "203.0.113.0/24", "REJECT")], [], "rule")[8] == "IP-CIDR,203.0.113.0/24,REJECT,no-resolve");
        Check("compile: mode is case-insensitive", MacRuleEngine.Compile([Suffix], [], "RULE").SequenceEqual(MacRuleEngine.Compile([Suffix], [], "rule")));
        Invalid("compile: unknown mode", () => MacRuleEngine.Compile([Suffix], [], "fastest"), "分流模式无效");
        Invalid("compile: invalid rule value", () => MacRuleEngine.Compile([new MacUserRule("DOMAIN", "bad value", "MAIN")], [], "rule"), "不能包含逗号或空格");
    }

    static void Preview()
    {
        var suffix = MacRuleEngine.Preview([Suffix], [Keyword], "www.example.com", null, "rule");
        Check("preview: suffix hit", suffix.Result == "命中第 1 条 · 直连" && suffix.Conflict == "" && suffix.Warnings.Length == 0, suffix.Result + " / " + suffix.Conflict);
        var earlier = MacRuleEngine.Preview([Suffix, Exact], [], "api.example.com", null, "rule");
        Check("preview: overlapping rows warn", earlier.Warnings.SequenceEqual(["第 2 条已被第 1 条完全覆盖（动作冲突），可调整顺序"]), string.Join(" / ", earlier.Warnings));
        Check("preview: earlier rule wins", earlier.Result == "命中第 1 条 · 直连" && earlier.Conflict == "冲突：第 2 条也匹配（主线路），以第 1 条为准",
            earlier.Result + " / " + earlier.Conflict);
        var remote = MacRuleEngine.Preview([new MacUserRule("DOMAIN", "example.com", "DIRECT")], [new MacUserRule("DOMAIN", "example.com", "REJECT")], "example.com", null, "rule");
        Check("preview: remote conflict named", remote.Conflict == "冲突：远程规则第 1 条也匹配（拦截），以第 1 条为准", remote.Conflict);
        var lan = MacRuleEngine.Preview([Suffix], [], "192.168.1.9", null, "rule");
        Check("preview: LAN precedes custom rules", lan.Result == "本地地址 · 优先直连" && lan.Conflict == "", lan.Result);
        var app = MacRuleEngine.Preview([App], [], "cdn.example.org", "google chrome", "rule");
        Check("preview: mac process name matches ignoring case", app.Result == "命中第 1 条 · 直连", app.Result);
        var china = MacRuleEngine.Preview([], [], "www.taobao.cn", null, "rule");
        Check("preview: built-in china", china.Result == "命中内置中国域名规则 · 直连", china.Result);
        var service = MacRuleEngine.Preview([], [], "claude.ai", null, "rule");
        Check("preview: built-in service", service.Result == "命中内置 AI 规则 · 主线路", service.Result);
        Check("preview: AI group", MacRuleEngine.Preview([], [], "claude.ai", null, "rule", ai: true).Result.Contains("AI 专线"));
        Check("preview: Google disabled", !MacRuleEngine.Preview([], [], "google.com", null, "rule").Result.Contains("Google"));
        Check("preview: Google enabled", MacRuleEngine.Preview([], [], "google.com", null, "rule", google: true).Result.Contains("Google 专线"));
        var none = MacRuleEngine.Preview([], [], "unmatched.invalid", null, "rule");
        Check("preview: offline fallback", none.Result.Contains("未命中可离线判断的规则", StringComparison.Ordinal), none.Result);
        var empty = MacRuleEngine.Preview([], [], "", null, "rule");
        Check("preview: empty target", empty.Result == "" && empty.Conflict == "");
        var keywordIp = MacRuleEngine.Preview([new MacUserRule("DOMAIN-KEYWORD", "192", "REJECT")], [], "203.0.113.7", null, "rule");
        Check("preview: keyword ignores literal IP", keywordIp.Result.Contains("未命中可离线判断的规则", StringComparison.Ordinal), keywordIp.Result);
        Check("preview: global", MacRuleEngine.Preview([Suffix], [], "example.com", null, "global").Result == "全局模式 · 主线路");
        Check("preview: direct", MacRuleEngine.Preview([Suffix], [], "example.com", null, "direct").Result == "直连模式 · 直连");
        Check("preview: warnings carried in every mode", MacRuleEngine.Preview([new MacUserRule("IP-CIDR", "10.0.0.0/8", "DIRECT")], [], "example.com", null, "global").Warnings.Length == 1);
        Invalid("preview: host must be a domain", () => MacRuleEngine.Preview([], [], "http://example.com/path", null, "rule"), "请输入纯域名");
        Invalid("preview: host must not carry a port", () => MacRuleEngine.Preview([], [], "example.com:443", null, "rule"), "请输入纯域名");
    }

    static void Warnings()
    {
        var lan = MacRuleEngine.Preview([new MacUserRule("IP-CIDR", "192.168.1.0/24", "DIRECT")], [], "example.com", null, "rule").Warnings;
        Check("warnings: LAN range is inert", lan.SequenceEqual(["第 1 条在本地直连范围内，不会生效"]), string.Join(" / ", lan));
        var covered = MacRuleEngine.Preview([new MacUserRule("DOMAIN-KEYWORD", "example", "DIRECT"), new MacUserRule("DOMAIN-SUFFIX", "example.com", "MAIN")], [], "example.com", null, "rule").Warnings;
        Check("warnings: keyword covers suffix", covered.SequenceEqual(["第 2 条已被第 1 条完全覆盖（动作冲突），可调整顺序"]), string.Join(" / ", covered));
        var sameAction = MacRuleEngine.Preview([new MacUserRule("DOMAIN-KEYWORD", "example", "DIRECT"), new MacUserRule("DOMAIN-SUFFIX", "example.com", "DIRECT")], [], "example.com", null, "rule").Warnings;
        Check("warnings: same action has no conflict tag", sameAction.SequenceEqual(["第 2 条已被第 1 条完全覆盖，可调整顺序"]), string.Join(" / ", sameAction));
        var reverse = MacRuleEngine.Preview([new MacUserRule("DOMAIN-SUFFIX", "example.com", "DIRECT"), new MacUserRule("DOMAIN-KEYWORD", "example", "MAIN")], [], "example.com", null, "rule").Warnings;
        Check("warnings: suffix cannot cover a keyword", reverse.Length == 0, string.Join(" / ", reverse));
        var remote = MacRuleEngine.Preview([new MacUserRule("DOMAIN", "api.example.com", "DIRECT")], [new MacUserRule("DOMAIN", "API.Example.COM", "REJECT")], "api.example.com", null, "rule").Warnings;
        Check("warnings: remote same target", remote.SequenceEqual(["冲突：第 1 条与远程规则的目标相同、动作不同，自定义规则优先"]), string.Join(" / ", remote));
        var disabled = MacRuleEngine.Preview([new MacUserRule("DOMAIN", "api.example.com", "DIRECT")], [new MacUserRule("DOMAIN", "api.example.com", "REJECT", false)], "api.example.com", null, "rule").Warnings;
        Check("warnings: disabled remote ignored", disabled.Length == 0, string.Join(" / ", disabled));
        var app = MacRuleEngine.Preview([App, new MacUserRule("PROCESS-NAME", "google chrome", "REJECT")], [], "example.com", null, "rule").Warnings;
        Check("warnings: duplicate process name", app.SequenceEqual(["第 2 条已被第 1 条完全覆盖（动作冲突），可调整顺序"]), string.Join(" / ", app));
        var ip = MacRuleEngine.Preview([new MacUserRule("IP-CIDR", "203.0.113.0/24", "DIRECT"), new MacUserRule("IP-CIDR", "203.0.113.128/25", "REJECT")], [], "example.com", null, "rule").Warnings;
        Check("warnings: wider prefix covers narrower", ip.SequenceEqual(["第 2 条已被第 1 条完全覆盖（动作冲突），可调整顺序"]), string.Join(" / ", ip));
        var disabledRow = MacRuleEngine.Preview([new MacUserRule("DOMAIN", "skip.test", "MAIN", false), new MacUserRule("DOMAIN", "skip.test", "REJECT")], [], "skip.test", null, "rule").Warnings;
        Check("warnings: disabled row cannot cover", disabledRow.Length == 0, string.Join(" / ", disabledRow));
    }

    static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) { Console.WriteLine("PASS " + name); return; }
        failures++;
        Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
    }

    static void Reject(string name, string json, string expected) =>
        Invalid(name, () => MacRuleEngine.Read(Json(json)), expected);

    static void Invalid(string name, Action action, string expected)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            Check(name, error.Message.Contains(expected, StringComparison.Ordinal), error.Message);
            return;
        }
        Check(name, false, "no exception");
    }
}
