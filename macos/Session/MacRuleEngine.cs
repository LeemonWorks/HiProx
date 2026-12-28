using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HiProx.PhaseOne;

// One custom routing row. The wire object keeps the 5.1.2 PascalCase shape the web UI already edits.
public sealed record MacUserRule(string Type, string Value, string Action, bool Enabled = true);

// Offline equivalent of the 5.1.2 self-defined routing for the mac phase-one profile.
// Validation text matches engine/UserRule.cs so both platforms report the same problems.
public static class MacRuleEngine
{
    public const string MainGroup = "HiProx-Session";
    public const string RuleMode = "rule";
    public const string GlobalMode = "global";
    public const string DirectMode = "direct";
    public const int MaxUserRules = 10_000;

    private const string LocalSource = "本地地址";
    private const string ChinaSource = "内置中国域名规则";
    private const string ServiceSource = "内置服务分流规则";

    // Same local ranges the 5.1.2 core puts ahead of every custom rule.
    private static readonly (string Type, string Value)[] LocalPrefixes =
    [
        ("IP-CIDR", "127.0.0.0/8"),
        ("IP-CIDR", "10.0.0.0/8"),
        ("IP-CIDR", "192.168.0.0/16"),
        ("IP-CIDR", "172.16.0.0/12"),
        ("IP-CIDR", "169.254.0.0/16"),
        ("IP-CIDR6", "::1/128"),
        ("IP-CIDR6", "fc00::/7"),
        ("IP-CIDR6", "fe80::/10")
    ];

    // Keep service suffixes in the same order as the desktop rule preview.
    private static readonly string[] ServiceSuffixes =
    [
        "google.com", "google.com.hk", "googleapis.com", "googleusercontent.com", "gstatic.com", "google.co.jp",
        "chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com", "claude.ai", "anthropic.com"
    ];

    private static readonly Regex KeywordShape = new(@"\A[A-Za-z0-9.-]{1,253}\z", RegexOptions.CultureInvariant);
    private static readonly Regex LabelShape = new(@"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant);
    private static readonly Regex ProcessShape = new(@"\A[\p{L}0-9_. +()\-]{1,100}\z", RegexOptions.CultureInvariant);

    // Accepts the wire payload as sent by the web UI: the rule array itself or the envelope holding "rules".
    public static List<MacUserRule> Read(JsonElement rules)
    {
        var rows = RuleRows(rules);
        var list = new List<MacUserRule>();
        foreach (var row in rows.EnumerateArray())
        {
            if (list.Count == MaxUserRules) throw new InvalidDataException($"自定义规则最多 {MaxUserRules} 条");
            try { list.Add(Normalize(Parse(row))); }
            catch (InvalidDataException error) { throw new InvalidDataException($"第 {list.Count + 1} 条 · " + error.Message, error); }
        }
        return list;
    }

    // Produces the same PascalCase objects the 5.1.2 host sends, so the shared UI needs no mapper.
    public static JsonArray Write(IEnumerable<MacUserRule> rules)
    {
        var array = new JsonArray();
        foreach (var rule in Rows(rules))
        {
            if (rule is null) continue;
            array.Add(new JsonObject
            {
                ["Type"] = Trimmed(rule.Type),
                ["Value"] = Trimmed(rule.Value),
                ["Action"] = Trimmed(rule.Action),
                ["Enabled"] = rule.Enabled
            });
        }
        return array;
    }

    // Core rule array: local LAN, custom, remote, built-in China and service, then the default route.
    public static string[] Compile(IEnumerable<MacUserRule> user, IEnumerable<MacUserRule> remote, string mode,
        string? google = null, string? ai = null, bool geoIp = false)
    {
        var rules = new List<string>();
        foreach (var entry in Ordered(user, remote, mode))
        {
            if (entry.Source == ServiceSource && google is null && Array.IndexOf(ServiceSuffixes, entry.Rule.Value) < 6)
                continue;
            var destination = entry.Source == ServiceSource
                ? (Array.IndexOf(ServiceSuffixes, entry.Rule.Value) < 6 ? google : ai) : null;
            rules.Add(destination is null ? Entry(entry.Rule) : $"DOMAIN-SUFFIX,{entry.Rule.Value},{destination}");
        }
        if (geoIp && mode == RuleMode) rules.Add("GEOIP,CN,DIRECT");
        rules.Add(Mode(mode) == DirectMode ? "MATCH,DIRECT" : "MATCH," + MainGroup);
        return rules.ToArray();
    }

    // Offline answer for the rule dock. Matches never touch the network, DNS or the core.
    public static (string Result, string Conflict, string[] Warnings) Preview(
        IEnumerable<MacUserRule> user, IEnumerable<MacUserRule> remote, string host, string? process, string mode,
        bool google = false, bool ai = false, string[]? remoteLabels = null)
    {
        var warnings = Warnings(user, remote);
        var selected = Mode(mode);
        if (selected == DirectMode) return ("直连模式 · 直连", "", warnings);
        if (selected == GlobalMode) return ("全局模式 · 主线路", "", warnings);
        var target = Target(host, process);
        if (target.Host is null && target.Address is null && target.Process is null) return ("", "", warnings);
        var remoteIndex = 0;
        var matches = Ordered(user, remote, selected)
            .Where(entry => entry.Source != ServiceSource || google || Array.IndexOf(ServiceSuffixes, entry.Rule.Value) >= 6)
            .Select(entry =>
            {
                if (entry.Source == ServiceSource)
                {
                    var isGoogle = Array.IndexOf(ServiceSuffixes, entry.Rule.Value) < 6;
                    return (Rule: entry.Rule with { Action = isGoogle ? "GOOGLE" : ai ? "AI" : "MAIN" },
                        Source: isGoogle ? "内置 Google 规则" : "内置 AI 规则");
                }
                if (entry.Source.StartsWith("远程规则第") && remoteLabels != null && remoteIndex < remoteLabels.Length)
                    return (entry.Rule, Source: remoteLabels[remoteIndex++]);
                return entry;
            })
            .Where(entry => Includes(entry.Rule, target.Host, target.Address, target.Process))
            .ToList();
        if (matches.Count == 0)
        {
            return target.Host is null && target.Address is null
                ? ("还需目的地址才能检查内置分流", "", warnings)
                : ("未命中可离线判断的规则 · 由内核继续检查 GEOIP（如已配置）和兜底规则", "", warnings);
        }
        var winner = matches[0];
        var result = winner.Source == LocalSource
            ? "本地地址 · 优先直连"
            : $"命中{winner.Source} · {ActionLabel(winner.Rule.Action)}";
        foreach (var later in matches.Skip(1))
        {
            if (later.Rule.Action == winner.Rule.Action) continue;
            return (result, $"冲突：{later.Source}也匹配（{ActionLabel(later.Rule.Action)}），以{winner.Source}为准", warnings);
        }
        return (result, "", warnings);
    }

    // Overlap and remote duplicate notices, matching the 5.1.2 list warnings including actions.
    internal static string[] Warnings(IEnumerable<MacUserRule> user, IEnumerable<MacUserRule> remote)
    {
        // Disabled rows keep their place in the numbering but never need a canonical value.
        var rows = Rows(user).Where(rule => rule is not null).Select(rule => rule.Enabled ? Normalize(rule) : rule).ToList();
        if (rows.Count == 0) return Array.Empty<string>();
        var others = Rows(remote).Where(rule => rule is not null && rule.Enabled).Select(Normalize).ToList();
        var alerts = new List<string>();
        for (var index = 0; index < rows.Count; index++)
        {
            var item = rows[index];
            if (!item.Enabled) continue;
            if (LocalPrefixes.Any(local => Covers(new MacUserRule(local.Type, local.Value, "DIRECT"), item)))
            {
                alerts.Add($"第 {index + 1} 条在本地直连范围内，不会生效");
                continue;
            }
            for (var earlier = 0; earlier < index; earlier++)
            {
                if (!Covers(rows[earlier], item)) continue;
                var conflict = rows[earlier].Action != item.Action ? "（动作冲突）" : "";
                alerts.Add($"第 {index + 1} 条已被第 {earlier + 1} 条完全覆盖{conflict}，可调整顺序");
                break;
            }
            if (others.Any(other => Key(other) == Key(item) && other.Action != item.Action))
                alerts.Add($"冲突：第 {index + 1} 条与远程规则的目标相同、动作不同，自定义规则优先");
        }
        return alerts.ToArray();
    }

    private static IEnumerable<(MacUserRule Rule, string Source)> Ordered(
        IEnumerable<MacUserRule> user, IEnumerable<MacUserRule> remote, string mode)
    {
        foreach (var (type, value) in LocalPrefixes) yield return (new MacUserRule(type, value, "DIRECT"), LocalSource);
        if (Mode(mode) != RuleMode) yield break;
        var index = 0;
        foreach (var rule in Rows(user))
        {
            index++;
            if (rule is not null && rule.Enabled) yield return (Normalize(rule), $"第 {index} 条");
        }
        index = 0;
        foreach (var rule in Rows(remote))
        {
            index++;
            if (rule is not null && rule.Enabled) yield return (Normalize(rule), $"远程规则第 {index} 条");
        }
        yield return (new MacUserRule("DOMAIN-SUFFIX", "cn", "DIRECT"), ChinaSource);
        foreach (var suffix in ServiceSuffixes) yield return (new MacUserRule("DOMAIN-SUFFIX", suffix, "MAIN"), ServiceSource);
    }

    private static MacUserRule Parse(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("空规则");
        var type = Field(row, "Type");
        var value = Field(row, "Value");
        var action = Field(row, "Action");
        if (type is null || value is null || action is null) throw new InvalidDataException("规则字段不完整");
        var enabled = true;
        if (row.TryGetProperty("Enabled", out var flag))
        {
            if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new InvalidDataException("启用状态无效");
            enabled = flag.GetBoolean();
        }
        return new MacUserRule(type, value, action, enabled);
    }

    private static MacUserRule Normalize(MacUserRule rule)
    {
        if (rule is null) throw new InvalidDataException("空规则");
        if (rule.Action is not ("MAIN" or "REJECT" or "DIRECT")) throw new InvalidDataException("不支持的分流动作");
        var raw = rule.Value?.Trim() ?? "";
        if (rule.Type == "PROCESS-NAME") return rule with { Value = ProcessName(raw) };
        if (rule.Type == "DOMAIN-KEYWORD")
        {
            if (!KeywordShape.IsMatch(raw)) throw new InvalidDataException("域名关键词仅支持英文字母、数字、点和连字符");
            return rule with { Value = raw.ToLowerInvariant() };
        }
        if (raw.Length == 0 || raw.Any(c => c == ',' || char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new InvalidDataException("请输入单个域名或网段，不能包含逗号或空格");
        if (rule.Type is "DOMAIN" or "DOMAIN-SUFFIX") return rule with { Value = Host(raw) };
        if (rule.Type is not ("IP-CIDR" or "IP-CIDR6")) throw new InvalidDataException("不支持的规则类型");
        return rule with { Value = Cidr(rule.Type, raw) };
    }

    // macOS keeps the application name only: no .exe requirement, no path, no separator or comma.
    private static string ProcessName(string raw)
    {
        if (!ProcessShape.IsMatch(raw)) throw new InvalidDataException("请输入应用名称，例如 Google Chrome，不带路径或通配符");
        return raw;
    }

    private static string Host(string raw)
    {
        try
        {
            var ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(raw).ToLowerInvariant();
            if (ascii.EndsWith('.')) ascii = ascii[..^1];
            if (ascii.Length is > 0 and <= 253 && !IPAddress.TryParse(ascii, out _) && ascii.Split('.').All(label => LabelShape.IsMatch(label)))
                return ascii;
        }
        catch (ArgumentException) { }
        throw new InvalidDataException("请输入纯域名，例如 example.com，不带网址前缀、端口或通配符");
    }

    private static string Cidr(string type, string raw)
    {
        var v6 = type == "IP-CIDR6";
        var pair = raw.Split('/');
        if (pair.Length > 2 || raw.Contains('%') || !IPAddress.TryParse(pair[0], out var address) ||
            v6 != (address.AddressFamily == AddressFamily.InterNetworkV6) || (!v6 && address.ToString() != pair[0]))
            throw new InvalidDataException(v6 ? "请输入 IPv6 地址或网段" : "请输入 IPv4 地址或网段");
        var text = pair.Length == 1 ? raw + (v6 ? "/128" : "/32") : raw;
        if (!IPNetwork.TryParse(text, out var network) || network.BaseAddress is null || !network.BaseAddress.Equals(address))
            throw new InvalidDataException("网段或前缀长度错误，请使用网络起始地址，例如 192.0.2.0/24");
        return network.ToString() ?? text;
    }

    private static string Entry(MacUserRule rule) =>
        rule.Type + "," + rule.Value + "," + (rule.Action == "MAIN" ? MainGroup : rule.Action) +
        (rule.Type.StartsWith("IP-", StringComparison.Ordinal) ? ",no-resolve" : "");

    private static bool Covers(MacUserRule earlier, MacUserRule later)
    {
        if (!earlier.Enabled) return false;
        if (later.Type == "PROCESS-NAME")
            return earlier.Type == "PROCESS-NAME" && string.Equals(earlier.Value, later.Value, StringComparison.OrdinalIgnoreCase);
        if (later.Type.StartsWith("IP-", StringComparison.Ordinal))
        {
            if (earlier.Type != later.Type) return false;
            var wide = IPNetwork.Parse(earlier.Value);
            var narrow = IPNetwork.Parse(later.Value);
            return wide.PrefixLength <= narrow.PrefixLength && narrow.BaseAddress is not null && wide.Contains(narrow.BaseAddress);
        }
        return later.Type switch
        {
            "DOMAIN" => Includes(earlier, later.Value, null, null),
            "DOMAIN-SUFFIX" => earlier.Type is ("DOMAIN-SUFFIX" or "DOMAIN-KEYWORD") && Includes(earlier, later.Value, null, null),
            "DOMAIN-KEYWORD" => earlier.Type == "DOMAIN-KEYWORD" && Includes(earlier, later.Value, null, null),
            _ => false
        };
    }

    private static bool Includes(MacUserRule rule, string? host, IPAddress? address, string? process)
    {
        if (rule.Type == "PROCESS-NAME") return string.Equals(rule.Value, process, StringComparison.OrdinalIgnoreCase);
        if (address is not null) return rule.Type.StartsWith("IP-", StringComparison.Ordinal) && IPNetwork.Parse(rule.Value).Contains(address);
        return rule.Type switch
        {
            "DOMAIN" => string.Equals(host, rule.Value, StringComparison.Ordinal),
            "DOMAIN-SUFFIX" => host is not null && (host == rule.Value || host.EndsWith("." + rule.Value, StringComparison.Ordinal)),
            "DOMAIN-KEYWORD" => host is not null && host.Contains(rule.Value, StringComparison.Ordinal),
            _ => false
        };
    }

    private static (string? Host, IPAddress? Address, string? Process) Target(string? host, string? process)
    {
        host = host?.Trim() ?? "";
        process = process?.Trim() ?? "";
        IPAddress? address = null;
        var name = host.Length == 0 || IPAddress.TryParse(host, out address) ? null : Host(host);
        return (name, address, process.Length == 0 ? null : ProcessName(process));
    }

    private static (string Type, string Value) Key(MacUserRule rule) =>
        (rule.Type, rule.Type == "PROCESS-NAME" ? rule.Value.ToUpperInvariant() : rule.Value);

    private static string ActionLabel(string action) => action switch
    {
        "GOOGLE" => "Google 专线", "AI" => "AI 专线",
        "DIRECT" => "直连",
        "REJECT" => "拦截",
        _ => "主线路"
    };

    private static string Mode(string mode)
    {
        var value = mode?.Trim().ToLowerInvariant() ?? "";
        return value switch
        {
            "" => RuleMode,
            RuleMode => RuleMode,
            GlobalMode => GlobalMode,
            DirectMode => DirectMode,
            _ => throw new InvalidDataException("分流模式无效")
        };
    }

    private static JsonElement RuleRows(JsonElement rules)
    {
        if (rules.ValueKind == JsonValueKind.Object && rules.TryGetProperty("rules", out var rows)) rules = rows;
        if (rules.ValueKind != JsonValueKind.Array) throw new InvalidDataException("缺少规则");
        return rules;
    }

    private static IEnumerable<MacUserRule> Rows(IEnumerable<MacUserRule>? rows) =>
        rows ?? Enumerable.Empty<MacUserRule>();

    private static string? Field(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Trimmed(string value) => value?.Trim() ?? "";
}
