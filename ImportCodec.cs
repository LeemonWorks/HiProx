using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlScalar = YamlDotNet.Core.Events.Scalar;

static class ImportCodec
{
    const int MaxText = 8_000_000;
    const int MaxDepth = 24;
    const int MaxEntries = 4096;
    const int MaxValues = 100_000;
    const int MaxDecodes = 4;
    static readonly UTF8Encoding Utf8 = new(false, true);

    sealed class InvalidNode(string message) : Exception(message) { }
    sealed class ImportLimit(string message) : Exception(message) { }
    sealed record BadValue(string Reason);
    // Keep the original YAML spelling, including leading zeroes in passwords and short IDs.
    sealed record Plain(string Text);
    enum Format { Auto, Clash, Outbound }

    public static List<Map> Parse(string text, List<string> errors) =>
        Parse(text, errors, out _, out _);

    internal static List<Map> Parse(string text, List<string> errors, out string title, out bool complete)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var importer = new Reader(errors);
        complete = true;
        try
        {
            importer.Text(text ?? "", "输入", 0);
        }
        catch (ImportLimit ex)
        {
            complete = false;
            errors.Add($"输入：{ex.Message}");
        }
        complete &= !importer.Incomplete;
        title = importer.Title;
        return importer.Nodes;
    }

    sealed class Reader(List<string> errors)
    {
        public readonly List<Map> Nodes = new();
        public string Title;
        public bool Incomplete;
        int entries, values, textSize;

        public void Text(string text, string at, int depth)
        {
            if (depth > MaxDecodes) throw new ImportLimit("文本包装层级超过限制");
            if (text.Length > MaxText) throw new ImportLimit("文本大小超过限制");
            textSize += text.Length;
            if (textSize > MaxText * 2)
                throw new ImportLimit("文本大小超过限制");
            text = text.TrimStart('\uFEFF');
            var trimmed = text.Trim();
            using (var comments = new StringReader(trimmed))
            {
                string comment;
                while ((comment = comments.ReadLine()) != null && (comment.TrimStart().StartsWith('#') || string.IsNullOrWhiteSpace(comment)))
                {
                    var match = Regex.Match(comment, @"^\s*#\s*(?:profile-title|subscription-name|title)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                    if (match.Success) Title ??= match.Groups[1].Value.Trim();
                }
            }
            string first = FirstContent(trimmed);
            if (first.Length == 0)
            {
                Reject(at, "没有节点");
                return;
            }
            if (LooksStructured(first))
            {
                Structured(trimmed, first, at, depth);
                return;
            }
            if (trimmed.Length > 0 && TryBase64(trimmed, out var decoded))
            {
                Decode(decoded, at, depth);
                return;
            }

            using var lines = new StringReader(text);
            string line;
            for (int number = 1; (line = lines.ReadLine()) != null; number++)
            {
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var location = $"{at}第 {number} 行";
                if (!line.Contains("://", StringComparison.Ordinal) && TryBase64(line, out decoded))
                    Decode(decoded, location, depth);
                else
                    Add(location, () => Link(line));
            }
        }

        void Decode(string decoded, string at, int depth)
        {
            if (depth >= MaxDecodes)
            {
                Incomplete = true;
                Reject(at, "Base64 嵌套过深");
            }
            else
                Text(decoded, $"{at}的 Base64 内容", depth + 1);
        }

        void Structured(string text, string first, string at, int depth)
        {
            if (first[0] is '{' or '[')
            {
                JsonDocument json = null;
                try
                {
                    json = JsonDocument.Parse(text, new JsonDocumentOptions {
                        MaxDepth = 128, CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });
                }
                catch (JsonException) { /* Flow-style YAML can also begin with { or [. */ }
                if (json != null)
                {
                    using (json) Root(JsonValue(json.RootElement), at, depth);
                    return;
                }
            }

            try
            {
                var yaml = new Parser(new StringReader(text));
                yaml.Consume<StreamStart>();
                int document = 0;
                while (yaml.TryConsume<DocumentStart>(out _))
                {
                    var root = YamlValue(yaml, 0);
                    yaml.Consume<DocumentEnd>();
                    Root(root, ++document == 1 ? at : $"{at}第 {document} 个文档", depth);
                }
                yaml.Consume<StreamEnd>();
            }
            catch (YamlException ex)
            {
                Incomplete = true;
                Reject($"{at}第 {ex.Start.Line} 行", "JSON 或 YAML 结构无效");
            }
        }

        void Root(object value, string at, int depth)
        {
            if (value is BadValue) Incomplete = true;
            if (value is Map root && (root.ContainsKey("proxies") || root.ContainsKey("outbounds")))
            {
                Title ??= MetadataTitle(root);
                if (Title == null && root.GetValueOrDefault("metadata") is Map metadata)
                    Title = MetadataTitle(metadata);
                if (root.TryGetValue("proxies", out var proxies))
                    Entries(proxies, $"{at}的 proxies", Format.Clash, depth);
                if (root.TryGetValue("outbounds", out var outbounds))
                    Entries(outbounds, $"{at}的 outbounds", Format.Outbound, depth);
            }
            else if (value is List<object>) Entries(value, at, Format.Auto, depth);
            else Item(value, at, Format.Auto, depth);
        }

        static string MetadataTitle(Map values)
        {
            foreach (var key in new[] { "profile-title", "subscription-name", "name", "title" })
            {
                string title = values.GetValueOrDefault(key) switch { Plain p => p.Text, string s => s, _ => null };
                if (!string.IsNullOrWhiteSpace(title)) return title;
            }
            return null;
        }

        void Entries(object value, string at, Format format, int depth)
        {
            if (value is not List<object> list || list.Count == 0)
            {
                Incomplete |= value is not List<object>;
                Reject(at, value is BadValue bad ? bad.Reason : "需要非空节点数组");
                return;
            }
            for (int i = 0; i < list.Count; i++)
                Item(list[i], $"{at}第 {i + 1} 项", format, depth);
        }

        void Item(object value, string at, Format format, int depth)
        {
            if (format != Format.Outbound && (value is string or Plain))
            {
                var text = Scalar(value);
                if (text.Contains("://", StringComparison.Ordinal) || TryBase64(text, out _))
                    Text(text, at, depth + 1);
                else
                    Reject(at, "需要节点对象或代理链接");
                return;
            }
            Add(at, () =>
            {
                var source = Object(value);
                CheckFields(source);
                if (format != Format.Clash && source.ContainsKey("protocol") &&
                    (format == Format.Outbound || !source.ContainsKey("type")))
                    return Xray(source);
                if (format == Format.Outbound || (format == Format.Auto &&
                    (source.ContainsKey("server_port") || source.ContainsKey("tag") && !source.ContainsKey("port"))))
                    return SingBox(source);
                return source;
            });
        }

        void Add(string at, Func<Map> convert)
        {
            CountEntry();
            try { Nodes.Add(Validate(convert())); }
            catch (InvalidNode ex) { errors.Add($"{at}：{ex.Message}"); }
        }

        void Reject(string at, string reason)
        {
            CountEntry();
            errors.Add($"{at}：{reason}");
        }

        void CountEntry()
        {
            if (++entries > MaxEntries) throw new ImportLimit("节点条目数超过限制");
        }

        void Count()
        {
            if (++values > MaxValues) throw new ImportLimit("结构字段数超过限制");
        }

        public object JsonValue(JsonElement value, int depth = 0)
        {
            Count();
            if (depth > MaxDepth) return new BadValue("节点结构层级超过限制");
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    var map = new Map();
                    string problem = null;
                    foreach (var property in value.EnumerateObject())
                    {
                        var item = JsonValue(property.Value, depth + 1);
                        try
                        {
                            if (!map.TryAdd(property.Name, item)) problem ??= "对象有重复字段";
                        }
                        catch (InvalidOperationException) { problem ??= "JSON 字段名编码无效"; }
                    }
                    return problem == null ? map : new BadValue(problem);
                case JsonValueKind.Array:
                    return value.EnumerateArray().Select(item => JsonValue(item, depth + 1)).ToList();
                case JsonValueKind.String:
                    try { return value.GetString(); }
                    catch (InvalidOperationException) { return new BadValue("JSON 文本编码无效"); }
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Null: return null;
                case JsonValueKind.Number:
                    if (value.TryGetInt64(out long number)) return number;
                    if (value.TryGetDouble(out double real) && double.IsFinite(real)) return real;
                    return new BadValue("数字超出范围");
                default: return new BadValue("无效 JSON 值");
            }
        }

        object YamlValue(IParser yaml, int depth)
        {
            Count();
            if (depth > MaxDepth)
            {
                SkipYamlValue(yaml);
                return new BadValue("节点结构层级超过限制");
            }
            if (yaml.TryConsume<AnchorAlias>(out _)) return new BadValue("不支持 YAML 别名或合并");
            if (yaml.TryConsume<YamlScalar>(out var scalar))
            {
                if (!scalar.Tag.IsEmpty && scalar.Tag.ToString() != "tag:yaml.org,2002:str")
                    return new BadValue("不支持 YAML 类型标签");
                if (scalar.Style != ScalarStyle.Plain || !scalar.Tag.IsEmpty) return scalar.Value;
                return new Plain(scalar.Value);
            }
            if (yaml.TryConsume<SequenceStart>(out var sequence))
            {
                var list = new List<object>();
                while (!yaml.TryConsume<SequenceEnd>(out _)) list.Add(YamlValue(yaml, depth + 1));
                return sequence.Tag.IsEmpty ? list : new BadValue("不支持 YAML 类型标签");
            }
            var mapping = yaml.Consume<MappingStart>();
            var map = new Map();
            string problem = mapping.Tag.IsEmpty ? null : "不支持 YAML 类型标签";
            while (!yaml.TryConsume<MappingEnd>(out _))
            {
                var key = YamlValue(yaml, depth + 1);
                var value = YamlValue(yaml, depth + 1);
                string name = key switch { string s => s, Plain p when !NonStringKey(p.Text) => p.Text, _ => null };
                if (name == null || name == "<<") problem ??= "YAML 对象键必须是字符串，不能使用合并键";
                else if (!map.TryAdd(name, value)) problem ??= "对象有重复字段";
            }
            return problem == null ? map : new BadValue(problem);
        }

        void SkipYamlValue(IParser yaml)
        {
            int nesting = 0;
            do
            {
                switch (yaml.Current)
                {
                    case MappingStart or SequenceStart: nesting++; break;
                    case MappingEnd or SequenceEnd: nesting--; break;
                    case YamlScalar or AnchorAlias: break;
                    default: throw new ImportLimit("无法跳过过深的 YAML 结构");
                }
                Count();
                yaml.MoveNext();
            } while (nesting > 0);
        }
    }

    static string FirstContent(string text)
    {
        using var lines = new StringReader(text);
        string line;
        while ((line = lines.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length != 0 && !line.StartsWith('#')) return line;
        }
        return "";
    }

    static bool LooksStructured(string line) =>
        line[0] is '{' or '[' or '%' or '?' || line == "---" || line.StartsWith("--- ") ||
        line == "-" || line.StartsWith("- ") || Regex.IsMatch(line, @"^[^:/]+:(?:\s|$)");

    static bool NonStringKey(string text) =>
        text.Length == 0 || text == "~" || text.Equals("null", StringComparison.OrdinalIgnoreCase) ||
        bool.TryParse(text, out _) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
        Regex.IsMatch(text, @"^[+-]?0[xob][0-9a-fA-F_]+$|^[+-]?\d[\d_]*$|^[+-]?\.(?:inf|nan)$", RegexOptions.IgnoreCase);

    static string Scalar(object value) => value switch
    {
        string text => text,
        Plain plain => plain.Text,
        BadValue bad => throw new InvalidNode(bad.Reason),
        _ => throw new InvalidNode("字段需要文本值")
    };

    static string Get(Map map, string key) => map.TryGetValue(key, out var value) ? Scalar(value) : "";

    static string Required(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidNode($"缺少 {field}");
        if (value.Any(char.IsControl)) throw new InvalidNode($"{field} 含控制字符");
        return value;
    }

    static Map Object(object value) => value switch
    {
        Map map => map,
        BadValue bad => throw new InvalidNode(bad.Reason),
        _ => throw new InvalidNode("需要节点或参数对象")
    };

    static Map Section(Map map, string key) => map.TryGetValue(key, out var value) ? Object(value) : new();

    static List<object> Array(object value) =>
        value as List<object> ?? throw new InvalidNode("字段需要数组");

    static object One(Map map, string key)
    {
        if (!map.TryGetValue(key, out var value)) throw new InvalidNode($"缺少 {key}");
        var list = Array(value);
        if (list.Count != 1) throw new InvalidNode($"{key} 必须恰好包含一项");
        return list[0];
    }

    static int Integer(object value, string field, int min = 0, int max = int.MaxValue)
    {
        int number;
        switch (value)
        {
            case int n: number = n; break;
            case long n when n >= int.MinValue && n <= int.MaxValue: number = (int)n; break;
            case string s when int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed):
                number = parsed; break;
            case Plain p when int.TryParse(p.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int plain):
                number = plain; break;
            default: throw new InvalidNode($"{field} 需要整数");
        }
        if (number < min || number > max) throw new InvalidNode($"{field} 数值超出范围");
        return number;
    }

    static bool Boolean(object value, string field)
    {
        if (value is bool flag) return flag;
        string text = value is long or int ? Convert.ToString(value, CultureInfo.InvariantCulture) : Scalar(value);
        if (bool.TryParse(text, out flag)) return flag;
        if (text is "0" or "1") return text == "1";
        throw new InvalidNode($"{field} 不是有效的布尔值");
    }

    static bool Flag(Map map, string key) => map.TryGetValue(key, out var value) && Boolean(value, key);

    static void Only(Map map, string fields, string context)
    {
        var allowed = fields.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (map.Keys.Any(key => !allowed.Contains(key, StringComparer.Ordinal)))
            throw new InvalidNode($"{context}含无法安全转换的字段");
    }

    static void Copy(Map to, Map from, string key, string target = null)
    {
        if (from.TryGetValue(key, out var value)) to[target ?? key] = value;
    }

    static void Put(Map map, string key, string value)
    {
        if (value.Length != 0) map[key] = value;
    }

    static void CheckFields(object value)
    {
        if (value is BadValue bad) throw new InvalidNode(bad.Reason);
        if (value is List<object> list)
        {
            foreach (var item in list) CheckFields(item);
        }
        if (value is not Map map) return;
        foreach (var pair in map)
        {
            string key = pair.Key.Replace("-", "").Replace("_", "").ToLowerInvariant();
            if (key is "dialerproxy" or "detour" or "proxysettings" or "proxyvia" or "via" or "relay" or "chain")
                throw new InvalidNode("不支持链式代理");
            if (pair.Key.EndsWith("-file", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.EndsWith("_file", StringComparison.OrdinalIgnoreCase) ||
                key is "file" or "cafile" or "capath" or "cafilepath" or "certificatefile" or "certificatepath" or
                "keyfile" or "keypath" or "privatekeyfile" or "privatekeypath" or "echconfigpath")
                throw new InvalidNode("不支持本地文件依赖");
            if (key == "headers") continue; // Header names are not configuration keys.
            CheckFields(pair.Value);
        }
    }

    internal static bool TryBase64(string text, out string decoded)
    {
        decoded = "";
        var clean = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\r' or '\n') continue;
            if (!(c is <= '\x7f' && char.IsLetterOrDigit(c)) && c is not ('+' or '/' or '_' or '-' or '=')) return false;
            clean.Append(c == '_' ? '/' : c == '-' ? '+' : c);
        }
        if (clean.Length == 0 || clean.Length % 4 == 1) return false;
        if (clean[^1] != '=') while (clean.Length % 4 != 0) clean.Append('=');
        try
        {
            decoded = Utf8.GetString(Convert.FromBase64String(clean.ToString()));
            return decoded.Length != 0 && !decoded.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException) { return false; }
    }

    static string Base64(string text) => TryBase64(text, out var result)
        ? result : throw new InvalidNode("Base64 内容无效");

    const string Credentials = "username password";
    const string Cert = "skip-cert-verify name-cert-verify fingerprint certificate private-key";
    const string Tls = Cert + " sni alpn";
    const string V2Tls = Cert + " tls servername alpn client-fingerprint reality-opts ech-opts";
    const string V2Transport = "network ws-opts grpc-opts h2-opts http-opts";

    static Map Validate(Map node)
    {
        CheckFields(node);
        var type = Get(node, "type").ToLowerInvariant();
        if (type == "https")
        {
            if (node.ContainsKey("tls") && !Flag(node, "tls"))
                throw new InvalidNode("HTTPS 与关闭 TLS 的选项冲突");
            node["tls"] = true;
            type = "http";
        }
        else if (type == "hy2") type = "hysteria2";
        else if (type == "socks") type = "socks5";
        if (type == "vless") RemoveVlessDefaults(node);
        if (type == "hysteria2")
        {
            // The bundled Hysteria2 outbound always enables UDP.
            if (node.Remove("udp", out var udp) && !Boolean(udp, "udp"))
                throw new InvalidNode("Hysteria2 内核不支持关闭 UDP");
            if (node.Remove("mport", out var alias))
            {
                string ports = PortList(Scalar(alias)).Text;
                if (node.ContainsKey("ports") && PortList(Get(node, "ports")).Text != ports)
                    throw new InvalidNode("Hysteria2 的 mport 与 ports 端口范围冲突");
                node["ports"] = ports;
            }
        }
        var fields = type switch
        {
            "wireguard" => "ip ipv6 private-key public-key pre-shared-key mtu udp reserved remote-dns-resolve dns persistent-keepalive",
            "ss" => "cipher password udp plugin plugin-opts udp-over-tcp udp-over-tcp-version smux client-fingerprint",
            "ssr" => "cipher password udp protocol protocol-param obfs obfs-param",
            "vmess" => "uuid cipher alterId udp packet-encoding packet-addr xudp global-padding authenticated-length smux " + V2Tls + " " + V2Transport,
            "vless" => "uuid flow encryption udp packet-encoding packet-addr xudp smux xhttp-opts " + V2Tls + " " + V2Transport,
            "trojan" => "password udp network ws-opts grpc-opts client-fingerprint reality-opts ech-opts smux ss-opts " + Tls,
            "anytls" => "password udp client-fingerprint ech-opts client-metadata idle-session-check-interval idle-session-timeout min-idle-session disable-reuse " + Tls,
            "socks5" => Credentials + " udp tls " + Cert,
            "http" => Credentials + " tls headers sni " + Cert,
            "snell" => "psk userkey udp version reuse mode obfs-opts client-fingerprint",
            "hysteria" => "auth auth-str protocol obfs ports up down up-speed down-speed hop-interval recv-window-conn recv-window disable-mtu-discovery fast-open ech-opts " + Tls,
            "hysteria2" => "password obfs obfs-password ports up down hop-interval handshake-timeout udp-mtu cwnd bbr-profile ech-opts " + Tls,
            "tuic" => "token uuid password ip heartbeat-interval reduce-rtt request-timeout udp-relay-mode congestion-controller disable-sni max-udp-relay-packet-size fast-open max-open-streams recv-window recv-window-conn disable-mtu-discovery max-datagram-frame-size udp-over-stream udp-over-stream-version cwnd bbr-profile ech-opts " + Tls,
            _ => throw new InvalidNode("不支持此节点协议")
        };
        if (ImplicitTls(type) && node.ContainsKey("tls"))
        {
            if (!Flag(node, "tls")) throw new InvalidNode("此协议必须使用 TLS");
            node.Remove("tls");
        }
        if (node.ContainsKey("interface-name") || node.ContainsKey("certificate") || node.ContainsKey("ca")) throw new InvalidNode("不支持绑定本机接口或外部证书文件");
        Only(node, "name type server port ip-version tfo mptcp routing-mark " + fields, "节点");
        node["type"] = type;
        node["server"] = Host(Get(node, "server"));
        if (!node.TryGetValue("port", out var port)) throw new InvalidNode("缺少 port");
        node["port"] = Integer(port, "port", 1, 65535);
        node["name"] = Get(node, "name").Trim() is { Length: > 0 } name
            ? Required(name, "name") : $"{type} {node["server"]}:{node["port"]}";
        if (type == "wireguard")
        {
            Need(node,"ip");
            foreach (var k in new[]{"private-key","public-key","pre-shared-key"})
            {
                if(k=="pre-shared-key" && !node.ContainsKey(k)) continue;
                var bytes=new byte[32];
                if(!Convert.TryFromBase64String(Need(node,k),bytes,out var size)||size!=32)
                    throw new InvalidNode("WireGuard 密钥格式错误");
            }
            node.Remove("reserved",out var reserved);
            Normalize(node,"udp remote-dns-resolve tfo mptcp","port mtu persistent-keepalive routing-mark","dns");
            if(reserved!=null){
                var values=Array(reserved);
                if(values.Count!=3)throw new InvalidNode("reserved 应为三个字节");
                node["reserved"]=values.Select(x=>Integer(x,"reserved",0,255)).ToList();
            }
            return node;
        }
        if (node.ContainsKey("up")) node["up"] = Bandwidth(node["up"]);
        if (node.ContainsKey("down")) node["down"] = Bandwidth(node["down"]);
        if (type == "hysteria2" && node.ContainsKey("hop-interval"))
        {
            var value = node["hop-interval"];
            string range = value is int or long ? $"{Integer(value, "hop-interval", 5)}" : Scalar(value);
            bool hasEnd = range.Contains('-');
            string end = Cut(ref range, '-');
            int start = HopSeconds(range);
            int last = hasEnd ? HopSeconds(end) : start;
            if (last < start) throw new InvalidNode("hop-interval 范围无效");
            node["hop-interval"] = hasEnd ? $"{start}-{last}" : $"{start}";
        }

        Normalize(node,
            "udp tls tfo mptcp skip-cert-verify udp-over-tcp packet-addr xudp global-padding authenticated-length reuse fast-open disable-mtu-discovery disable-sni reduce-rtt udp-over-stream disable-reuse",
            "port alterId version routing-mark udp-over-tcp-version up-speed down-speed recv-window recv-window-conn heartbeat-interval request-timeout max-udp-relay-packet-size max-open-streams max-datagram-frame-size udp-over-stream-version idle-session-check-interval idle-session-timeout min-idle-session cwnd handshake-timeout udp-mtu" +
                (type == "hysteria" ? " hop-interval" : ""),
            "alpn", "headers", true);
        if (node.ContainsKey("ports")) node["ports"] = PortList(Get(node, "ports")).Text;
        if (type == "snell" && node.TryGetValue("version", out var version)) Integer(version, "version", 1, 6);

        if (type == "ss" && Get(node, "cipher") == "none") node.TryAdd("password", "");
        else if (type is "ss" or "ssr" or "trojan" or "anytls" or "hysteria2") Need(node, "password");
        if (type is "ss" or "ssr" or "vmess") Need(node, "cipher");
        if (type == "ss")
            Choice(Get(node, "cipher"), "cipher",
                "none aes-128-ctr aes-192-ctr aes-256-ctr aes-128-cfb aes-192-cfb aes-256-cfb aes-128-gcm aes-192-gcm aes-256-gcm " +
                "aes-128-ccm aes-192-ccm aes-256-ccm aes-128-gcm-siv aes-256-gcm-siv chacha20 chacha20-ietf xchacha20 " +
                "chacha20-ietf-poly1305 xchacha20-ietf-poly1305 chacha8-ietf-poly1305 2022-blake3-aes-128-gcm " +
                "2022-blake3-aes-256-gcm 2022-blake3-chacha20-poly1305 lea-128-gcm lea-192-gcm lea-256-gcm " +
                "rabbit128-poly1305 aegis-128l aegis-256 aez-384 deoxys-ii-256-128 rc4-md5");
        if (type == "vmess")
        {
            node.TryAdd("alterId", 0);
            Choice(Get(node, "cipher"), "cipher", "auto none zero aes-128-gcm chacha20-poly1305");
        }
        if ((type is "vmess" or "vless") || type == "tuic" && !node.ContainsKey("token"))
        {
            if (!Guid.TryParseExact(Need(node, "uuid"), "D", out _))
                throw new InvalidNode("uuid 格式无效");
        }
        if (type == "vless")
        {
            var flow = Get(node, "flow");
            if (flow.Length != 0 && (flow != "xtls-rprx-vision" || !Flag(node, "tls") ||
                Get(node, "network") is not ("" or "tcp" or "raw")))
                throw new InvalidNode("无法转换此 VLESS flow 与传输的组合");
            if (Get(node, "encryption") == "none") node.Remove("encryption");
        }
        if (node.ContainsKey("packet-encoding"))
            Choice(Get(node, "packet-encoding"), "packet-encoding", "packetaddr packet xudp", true);
        if (type == "ssr")
        {
            Choice(Need(node, "protocol"), "protocol",
                "origin auth_aes128_md5 auth_aes128_sha1 auth_chain_a auth_chain_b auth_sha1_v4");
            Choice(Need(node, "obfs"), "obfs",
                "plain http_post http_simple random_head tls1.2_ticket_auth tls1.2_ticket_fastauth");
        }
        if (type == "ss" && Get(node, "cipher").StartsWith("2022-blake3-", StringComparison.Ordinal))
        {
            int length = Get(node, "cipher") switch
            {
                "2022-blake3-aes-128-gcm" => 16,
                "2022-blake3-aes-256-gcm" or "2022-blake3-chacha20-poly1305" => 32,
                _ => throw new InvalidNode("不支持此 Shadowsocks 2022 加密方式")
            };
            foreach (string secret in Get(node, "password").Split(':'))
            {
                var buffer = new byte[length];
                if (!Convert.TryFromBase64String(secret, buffer, out int written) || written != length)
                    throw new InvalidNode("Shadowsocks 2022 密钥格式或长度无效");
            }
        }
        if (type == "snell") Need(node, "psk");
        if (type == "tuic")
        {
            if (node.ContainsKey("token"))
            {
                Need(node, "token");
                if (node.ContainsKey("uuid") || node.ContainsKey("password"))
                    throw new InvalidNode("TUIC token 与 uuid/password 不能同时使用");
            }
            else Need(node, "password");
            if (node.ContainsKey("udp-relay-mode"))
                Choice(Get(node, "udp-relay-mode"), "udp-relay-mode", "native quic");
            if (node.ContainsKey("congestion-controller"))
                Choice(Get(node, "congestion-controller"), "congestion-controller", "cubic new_reno bbr");
        }
        if (type == "hysteria")
        {
            if (node.ContainsKey("auth") && node.ContainsKey("auth-str"))
                throw new InvalidNode("Hysteria auth 与 auth-str 不能同时使用");
            if (node.ContainsKey("auth")) Need(node, "auth");
            if (node.ContainsKey("protocol")) Choice(Get(node, "protocol"), "protocol", "udp wechat-video faketcp");
            if ((!node.ContainsKey("up") && !node.ContainsKey("up-speed")) ||
                (!node.ContainsKey("down") && !node.ContainsKey("down-speed")))
                throw new InvalidNode("Hysteria 缺少上下行速率");
            foreach (var direction in new[] { "up", "down" })
                if (node.TryGetValue(direction + "-speed", out var speed))
                {
                    if (node.ContainsKey(direction)) throw new InvalidNode("Hysteria 速率字段重复");
                    node[direction] = $"{Integer(speed, direction + "-speed", 1)} Mbps";
                    node.Remove(direction + "-speed");
                }
        }
        if (type == "hysteria2")
        {
            if (node.ContainsKey("obfs"))
            {
                Choice(Get(node, "obfs"), "obfs", "salamander");
                Need(node, "obfs-password");
            }
            else if (node.ContainsKey("obfs-password")) throw new InvalidNode("缺少 obfs");
        }
        if ((type is "http" or "socks5") && node.ContainsKey("password") && Get(node, "username").Length == 0)
            throw new InvalidNode("代理认证缺少 username");

        ValidateOptions(node, type);
        return node;
    }

    static void RemoveVlessDefaults(Map node)
    {
        bool foundAid = false;
        foreach (string key in new[] { "alterId", "alter-id", "alter_id", "aid" })
        {
            if (!node.Remove(key, out var aid)) continue;
            if (foundAid) throw new InvalidNode("VLESS 含重复的 alterId");
            Integer(aid, key, 0, 0);
            foundAid = true;
        }
        if (node.Remove("cipher", out var cipher)) Choice(Scalar(cipher).ToLowerInvariant(), "cipher", "auto none");
        foreach (string key in new[] { "global-padding", "authenticated-length" })
            if (node.Remove(key, out var flag) && Boolean(flag, key))
                throw new InvalidNode("VLESS 不支持 VMess 的填充或长度校验");
    }

    static string Need(Map map, string key) => Required(Get(map, key), key);

    static void Choice(string value, string field, string choices, bool allowEmpty = false)
    {
        if (!(allowEmpty && value.Length == 0) && !choices.Split(' ').Contains(value, StringComparer.Ordinal))
            throw new InvalidNode($"{field} 的取值不受支持");
    }

    static string Host(string host)
    {
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        if (host.Length > 253 || host.Contains('%') || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new InvalidNode("缺少 server 或服务器地址无效");
        return host;
    }

    static string Bandwidth(object value)
    {
        string text = value is long or int ? Convert.ToString(value, CultureInfo.InvariantCulture) : Scalar(value);
        var rate = Regex.Match(text, @"\A([0-9]+)(?:[ \t]*([kKmMgGtT]?)([bB])(?:ps|/s))?\z");
        if (!rate.Success || !int.TryParse(rate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int amount) ||
            amount <= 0 || amount > 1_000_000 ||
            rate.Groups[3].Value == "b" && rate.Groups[2].Value.Length == 0 && amount < 8)
            throw new InvalidNode("上下行速率无效");
        return rate.Groups[3].Success
            ? $"{amount} {rate.Groups[2].Value.ToUpperInvariant()}{rate.Groups[3].Value}ps"
            : $"{amount} Mbps";
    }

    static void Normalize(Map map, string bools = "", string ints = "", string lists = "", string headers = "",
        bool leaveObjects = false)
    {
        var flags = bools.Split(' ');
        var numbers = ints.Split(' ');
        var arrays = lists.Split(' ');
        var headerKeys = headers.Split(' ');
        foreach (var key in map.Keys.ToArray())
        {
            var value = map[key];
            if (flags.Contains(key)) map[key] = Boolean(value, key);
            else if (numbers.Contains(key)) map[key] = Integer(value, key);
            else if (arrays.Contains(key)) map[key] = Strings(value);
            else if (headerKeys.Contains(key)) map[key] = Headers(value, false);
            else if (!leaveObjects || !key.EndsWith("-opts", StringComparison.Ordinal) && key != "smux")
            {
                var text = Scalar(value);
                if (key is not ("certificate" or "private-key") && text.Any(char.IsControl))
                    throw new InvalidNode("文本参数含控制字符");
                map[key] = text;
            }
        }
    }

    static List<object> Strings(object value) =>
        Array(value).Select(item => (object)Required(Scalar(item), "数组项")).ToList();

    static Map Headers(object value, bool multi)
    {
        var headers = new Map(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Object(value))
        {
            if (!Regex.IsMatch(pair.Key, @"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$"))
                throw new InvalidNode("HTTP 请求头名称无效");
            var data = pair.Value is List<object> list ? list : new List<object> { pair.Value };
            var strings = data.Select(item => Scalar(item)).ToList();
            if (strings.Count == 0 || strings.Any(s => s.Any(char.IsControl)) || !multi && strings.Count != 1)
                throw new InvalidNode("无法转换 HTTP 请求头值");
            if (!headers.TryAdd(pair.Key, multi ? strings : strings[0]))
                throw new InvalidNode("HTTP 请求头重复");
        }
        return headers;
    }

    static void ValidateOptions(Map node, string type)
    {
        var network = Get(node, "network");
        if (network == "raw") node["network"] = network = "tcp";
        string transports = type switch
        {
            "trojan" => "tcp ws grpc",
            "vmess" => "tcp ws grpc http h2",
            "vless" => "tcp ws grpc http h2 xhttp",
            _ => "tcp"
        };
        Choice(network, "network", transports, true);
        foreach (var option in new[] { "ws", "grpc", "http", "h2", "xhttp" })
        {
            string key = option + "-opts";
            if (!node.ContainsKey(key)) continue;
            if (network != option) throw new InvalidNode("传输类型和传输选项不匹配");
            var opts = Section(node, key);
            switch (option)
            {
                case "ws":
                    Options(opts, "path headers max-early-data early-data-header-name v2ray-http-upgrade v2ray-http-upgrade-fast-open",
                        "v2ray-http-upgrade v2ray-http-upgrade-fast-open", "max-early-data", headers: "headers");
                    break;
                case "grpc":
                    Options(opts, "grpc-service-name grpc-user-agent ping-interval max-connections min-streams max-streams",
                        ints: "ping-interval max-connections min-streams max-streams");
                    break;
                case "http":
                    Only(opts, "method path headers", "HTTP 传输");
                    if (opts.TryGetValue("headers", out var httpHeaders)) opts.Remove("headers");
                    Normalize(opts, lists: "path");
                    if (httpHeaders != null) opts["headers"] = Headers(httpHeaders, true);
                    break;
                case "h2": Options(opts, "host path", lists: "host"); break;
                case "xhttp":
                    Options(opts, "path host mode headers no-grpc-header", "no-grpc-header", headers: "headers");
                    Choice(Get(opts, "mode"), "xhttp mode", "auto packet-up stream-up stream-one", true);
                    break;
            }
        }
        if (node.ContainsKey("reality-opts"))
        {
            if (type != "trojan" && !Flag(node, "tls")) throw new InvalidNode("REALITY 需要启用 TLS");
            var reality = Section(node, "reality-opts");
            Options(reality, "public-key short-id support-x25519mlkem768", "support-x25519mlkem768");
            var key = Need(reality, "public-key");
            if (!Regex.IsMatch(key, @"^[a-zA-Z0-9_-]{43}$"))
                throw new InvalidNode("REALITY public-key 格式无效");
            string sid = Get(reality, "short-id");
            if (sid.Length % 2 != 0 || !Regex.IsMatch(sid, @"^[0-9a-fA-F]{0,16}$"))
                throw new InvalidNode("REALITY short-id 格式无效");
        }
        if (node.ContainsKey("ech-opts"))
            Options(Section(node, "ech-opts"), "enable config query-server-name", "enable");
        if (node.ContainsKey("ss-opts"))
            Options(Section(node, "ss-opts"), "enabled method password", "enabled");
        if (node.ContainsKey("smux"))
            Options(Section(node, "smux"), "enabled protocol max-connections min-streams max-streams padding statistic only-tcp",
                "enabled padding statistic only-tcp", "max-connections min-streams max-streams");
        if (node.ContainsKey("obfs-opts"))
        {
            var opts = Section(node, "obfs-opts");
            Options(opts, "mode host");
            Choice(Need(opts, "mode"), "obfs mode", "http tls");
        }
        if (node.ContainsKey("plugin") || node.ContainsKey("plugin-opts")) PluginOptions(node);
        if (node.ContainsKey("certificate") || node.ContainsKey("private-key"))
        {
            string cert = Get(node, "certificate"), key = Get(node, "private-key");
            if (!PemEncoding.TryFind(cert, out var certPem) || !cert.AsSpan()[certPem.Label].SequenceEqual("CERTIFICATE") ||
                !PemEncoding.TryFind(key, out var keyPem) || !key.AsSpan()[keyPem.Label].EndsWith("PRIVATE KEY", StringComparison.Ordinal) ||
                !cert.TrimStart().StartsWith("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal) ||
                !key.TrimStart().StartsWith("-----BEGIN ", StringComparison.Ordinal))
                throw new InvalidNode("证书与私钥必须成对提供内联 PEM，不支持文件路径");
        }
        if ((type is "vmess" or "vless" or "socks5" or "http") && !Flag(node, "tls"))
            foreach (string field in (Tls + " servername client-fingerprint ech-opts").Split(' '))
            {
                if (!node.TryGetValue(field, out var value)) continue;
                if (value is false or "" || value is List<object> { Count: 0 }) node.Remove(field);
                else throw new InvalidNode("TLS 参数需要启用 TLS");
            }
    }

    static void Options(Map opts, string fields, string bools = "", string ints = "", string lists = "", string headers = "")
    {
        Only(opts, fields, "节点选项");
        Normalize(opts, bools, ints, lists, headers);
    }

    static void PluginOptions(Map node)
    {
        string plugin = Get(node, "plugin");
        var opts = Section(node, "plugin-opts");
        switch (plugin)
        {
            case "obfs":
                Options(opts, "mode host");
                Choice(Need(opts, "mode"), "插件 mode", "http tls");
                break;
            case "v2ray-plugin":
            case "gost-plugin":
                Options(opts, "mode host path tls mux headers fingerprint skip-cert-verify name-cert-verify v2ray-http-upgrade",
                    "tls mux skip-cert-verify v2ray-http-upgrade", headers: "headers");
                Choice(Get(opts, "mode"), "插件 mode", "websocket", true);
                break;
            case "shadow-tls":
                Options(opts, "host password version", ints: "version");
                Need(opts, "host");
                Need(opts, "password");
                if (opts.TryGetValue("version", out var version)) Integer(version, "插件 version", 1, 3);
                break;
            case "restls":
                Options(opts, "host password version-hint restls-script");
                Need(opts, "host");
                Need(opts, "password");
                break;
            case "jls":
                Options(opts, "host username password alpn", lists: "alpn");
                Need(opts, "host");
                Need(opts, "username");
                Need(opts, "password");
                break;
            default: throw new InvalidNode("不支持此 Shadowsocks 插件或外部程序");
        }
    }

    static string Cut(ref string text, char separator)
    {
        int index = text.IndexOf(separator);
        if (index < 0) return "";
        string suffix = text[(index + 1)..];
        text = text[..index];
        return suffix;
    }

    static string Unescape(string text)
    {
        if (!text.Contains('%')) return text;
        var result = new StringBuilder(text.Length);
        var bytes = new List<byte>();
        for (int i = 0; i < text.Length;)
        {
            if (text[i] != '%')
            {
                result.Append(text[i++]);
                continue;
            }
            bytes.Clear();
            while (i < text.Length && text[i] == '%')
            {
                if (i + 2 >= text.Length || !byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out byte value))
                    throw new InvalidNode("链接百分号编码无效");
                bytes.Add(value);
                i += 3;
            }
            try { result.Append(Utf8.GetString(bytes.ToArray())); }
            catch (DecoderFallbackException) { throw new InvalidNode("链接含无效的 UTF-8 编码"); }
        }
        return result.ToString();
    }

    sealed class Query
    {
        readonly Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);

        public Query(string text, char separator = '&', bool unescape = true)
        {
            if (text.Length == 0) return;
            foreach (string segment in text.Split(separator))
            {
                string key = segment;
                string value = Cut(ref key, '=');
                if (key.Length == 0 || !fields.TryAdd(unescape ? Unescape(key) : key, unescape ? Unescape(value) : value))
                    throw new InvalidNode("链接含空参数或重复参数");
            }
        }

        public string Take(params string[] names) => TakeOptional(names) ?? "";

        public string TakeOptional(params string[] names)
        {
            string result = null;
            foreach (var name in names)
                if (fields.Remove(name, out var value))
                {
                    if (result != null) throw new InvalidNode("链接有含义重复的参数");
                    result = value;
                }
            return result;
        }

        public void Set(Map target, string key, params string[] names) => Put(target, key, Take(names));

        public void Done()
        {
            if (fields.Count != 0) throw new InvalidNode("链接含无法安全转换的参数");
        }
    }

    static (string Server, string Ports) Endpoint(string address)
    {
        if (address.StartsWith('['))
        {
            int end = address.IndexOf(']');
            if (end < 0 || end + 1 < address.Length && address[end + 1] != ':')
                throw new InvalidNode("IPv6 地址格式无效");
            string host = address[1..end];
            if (Uri.CheckHostName(host) != UriHostNameType.IPv6) throw new InvalidNode("IPv6 地址格式无效");
            return (host, end + 1 == address.Length ? "" : Required(address[(end + 2)..], "port"));
        }
        int colon = address.IndexOf(':');
        if (colon < 0) return (Host(address), "");
        return (Host(address[..colon]), Required(address[(colon + 1)..], "port"));
    }

    static (int First, string Text) PortList(string text)
    {
        var ranges = text.Split(',');
        if (ranges.Length > 64) throw new InvalidNode("跳跃端口范围过多");
        int first = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            string start = ranges[i].Trim();
            bool range = start.Contains('-');
            string end = Cut(ref start, '-');
            int low = Integer(start, "port", 1, 65535);
            ranges[i] = range ? $"{low}-{Integer(end, "port", low, 65535)}" : $"{low}";
            if (i == 0) first = low;
        }
        return (first, string.Join(",", ranges));
    }

    static Map NewNode(string type, object server, object port, string name = "") => new()
    {
        ["type"] = type, ["server"] = server, ["port"] = port, ["name"] = name
    };

    static Map Link(string line)
    {
        if (line.Length > 64 * 1024) throw new InvalidNode("单条链接过长");
        if (line.Any(char.IsControl)) throw new InvalidNode("链接含控制字符");
        int separator = line.IndexOf("://", StringComparison.Ordinal);
        if (separator < 1) throw new InvalidNode("无法识别为节点链接或 Base64");
        string scheme = line[..separator].ToLowerInvariant();
        string body = line[(separator + 3)..];
        string name = Unescape(Cut(ref body, '#'));
        var query = new Query(Cut(ref body, '?'));

        if (scheme == "ssr")
        {
            query.Done();
            return Ssr(body, name);
        }
        if (scheme == "vmess" && !body.Contains('@'))
        {
            query.Done();
            return VmessShare(body, name);
        }

        string type = scheme switch
        {
            "hy2" => "hysteria2", "socks" or "socks5" or "socks5h" => "socks5", "https" => "http",
            "ss" or "vmess" or "vless" or "trojan" or "anytls" or "hysteria" or "hysteria2" or "tuic" or "http" or "snell" => scheme,
            _ => throw new InvalidNode("不支持此链接协议")
        };
        bool legacySs = type == "ss" && !body.Contains('@');
        if (legacySs)
        {
            var encoded = Unescape(body);
            if (!TryBase64(encoded, out body)) body = Base64(encoded.TrimEnd('/'));
        }
        int at = body.LastIndexOf('@');
        string user = at < 0 ? "" : body[..at];
        string address = at < 0 ? body : body[(at + 1)..];
        string path = Cut(ref address, '/');
        if (path.Length != 0) throw new InvalidNode("链接地址含不受支持的路径");
        var (server, ports) = Endpoint(address);
        bool hopping = type is "hysteria" or "hysteria2";
        if (ports.Length == 0 && hopping) ports = "443";
        var node = NewNode(type, server, ports, name);
        if (hopping)
        {
            var portList = PortList(ports);
            node["port"] = portList.First;
            if (ports.Contains(',') || ports.Contains('-')) node["ports"] = portList.Text;
            string multiport = query.Take("mport", "ports");
            if (multiport.Length != 0)
            {
                if (node.ContainsKey("ports")) throw new InvalidNode("跳跃端口重复");
                node["ports"] = PortList(multiport).Text;
            }
        }

        switch (type)
        {
            case "ss":
                if (!legacySs)
                {
                    user = Unescape(user);
                    if (!user.Contains(':')) user = Base64(user);
                }
                node["password"] = Cut(ref user, ':');
                node["cipher"] = user;
                string plugin = query.Take("plugin");
                if (plugin.Length != 0) SharePlugin(node, plugin);
                query.Set(node, "udp", "udp");
                query.Set(node, "udp-over-tcp", "uot");
                break;
            case "vless":
            case "vmess":
                node["uuid"] = Unescape(user);
                if (type == "vless")
                {
                    query.Set(node, "encryption", "encryption");
                    query.Set(node, "flow", "flow");
                    if (query.TakeOptional("alterId", "alter-id", "alter_id", "aid") is string zero) node["alterId"] = zero;
                    if (query.TakeOptional("cipher") is string defaultCipher) node["cipher"] = defaultCipher;
                    foreach (string flag in new[] { "global-padding", "authenticated-length" })
                        if (query.TakeOptional(flag) is string value) node[flag] = value;
                }
                else
                {
                    node["cipher"] = query.Take("encryption", "scy") is { Length: > 0 } cipher ? cipher : "auto";
                    query.Set(node, "alterId", "aid");
                }
                query.Set(node, "packet-encoding", "packetEncoding", "packet-encoding");
                query.Set(node, "udp", "udp");
                ShareTransport(node, query);
                ShareTls(node, query, false, "");
                break;
            case "trojan":
            case "anytls":
                node["password"] = Unescape(user);
                query.Set(node, "udp", "udp");
                if (type == "trojan") ShareTransport(node, query);
                ShareTls(node, query, true, "tls");
                break;
            case "http":
            case "socks5":
                if (type == "socks5") query.Set(node, "udp", "udp");
                if (at >= 0)
                {
                    string password = Cut(ref user, ':');
                    node["username"] = Required(Unescape(user), "username");
                    node["password"] = Unescape(password);
                }
                // An HTTP URL without an explicit port is indistinguishable from a subscription URL.
                ShareTls(node, query, false, scheme == "https" ? "tls" : "");
                if ((scheme is "http" or "https") && Flag(node, "tls") != (scheme == "https"))
                    throw new InvalidNode("HTTP 链接的协议与 TLS 参数冲突");
                break;
            case "hysteria":
                string auth = query.Take("auth");
                if (auth.Length != 0 && at >= 0) throw new InvalidNode("Hysteria 认证参数重复");
                Put(node, "auth-str", at >= 0 ? Unescape(user) : auth);
                query.Set(node, "protocol", "protocol");
                query.Set(node, "obfs", "obfsParam", "obfs-password");
                string obfs = query.Take("obfs");
                if (obfs is not ("" or "xplus") || obfs == "xplus" && !node.ContainsKey("obfs"))
                    throw new InvalidNode("无法转换 Hysteria 混淆参数");
                query.Set(node, "up", "upmbps", "up");
                query.Set(node, "down", "downmbps", "down");
                query.Set(node, "hop-interval", "hopInterval");
                ShareTls(node, query, true, "tls");
                break;
            case "hysteria2":
                node["password"] = Unescape(user);
                query.Set(node, "obfs", "obfs");
                query.Set(node, "obfs-password", "obfs-password");
                query.Set(node, "up", "upmbps", "up");
                query.Set(node, "down", "downmbps", "down");
                query.Set(node, "hop-interval", "hopInterval", "hop-interval");
                ShareTls(node, query, true, "tls");
                break;
            case "tuic":
                if (user.Contains(':'))
                {
                    node["password"] = Unescape(Cut(ref user, ':'));
                    node["uuid"] = Unescape(user);
                }
                else node["token"] = Unescape(user);
                query.Set(node, "udp-relay-mode", "udp_relay_mode", "udp-relay-mode");
                query.Set(node, "congestion-controller", "congestion_control", "congestion-controller");
                query.Set(node, "reduce-rtt", "reduce_rtt", "zero_rtt_handshake", "reduce-rtt");
                query.Set(node, "disable-sni", "disable_sni", "disable-sni");
                query.Set(node, "heartbeat-interval", "heartbeat_interval", "heartbeat-interval");
                ShareTls(node, query, true, "tls");
                break;
            case "snell":
                node["psk"] = Unescape(user);
                query.Set(node, "version", "version");
                string mode = query.Take("obfs");
                string host = query.Take("obfs-host");
                if (mode.Length != 0 || host.Length != 0)
                    node["obfs-opts"] = new Map { ["mode"] = mode, ["host"] = host };
                break;
        }
        query.Done();
        return node;
    }

    static void SharePlugin(Map node, string spec)
    {
        string options = Cut(ref spec, ';');
        var query = new Query(options, ';', unescape: false);
        var opts = new Map();
        var plugin = spec switch { "simple-obfs" or "obfs-local" => "obfs", _ => spec };
        switch (plugin)
        {
            case "obfs":
                query.Set(opts, "mode", "obfs", "mode");
                query.Set(opts, "host", "obfs-host", "host");
                break;
            case "v2ray-plugin":
            case "gost-plugin":
                query.Set(opts, "mode", "mode");
                query.Set(opts, "host", "host");
                query.Set(opts, "path", "path");
                // SIP003 treats a bare option as present; mux=0 disables it.
                foreach (var flag in new[] { "tls", "mux", "skip-cert-verify" })
                {
                    string value = query.TakeOptional(flag);
                    if (value != null) opts[flag] = value.Length == 0 ? true : Boolean(value, flag);
                }
                query.Set(opts, "fingerprint", "fingerprint");
                break;
            case "shadow-tls":
                query.Set(opts, "host", "host");
                query.Set(opts, "password", "password");
                query.Set(opts, "version", "version");
                break;
            default: throw new InvalidNode("不支持此 Shadowsocks 插件或外部程序");
        }
        query.Done();
        node["plugin"] = plugin;
        node["plugin-opts"] = opts;
    }

    static void ShareTransport(Map node, Query query)
    {
        string network = query.Take("type", "network", "net").ToLowerInvariant();
        string header = query.Take("headerType");
        if (header == "http" && (network is "" or "tcp" or "raw")) network = "http";
        else if (header is not ("" or "none")) throw new InvalidNode("传输伪装类型不受支持");
        string path = query.Take("path");
        string host = query.Take("host");
        string service = query.Take("serviceName");
        string mode = query.Take("mode");
        string ed = query.Take("ed");
        string eh = query.Take("eh");
        string authority = query.Take("authority");
        if (authority.Length != 0) throw new InvalidNode("无法转换 gRPC authority");
        if (service.Length != 0 && network != "grpc" || mode.Length != 0 && network is not ("grpc" or "xhttp") ||
            (ed.Length != 0 || eh.Length != 0) && network is not ("ws" or "httpupgrade"))
            throw new InvalidNode("传输参数与类型不匹配");
        Transport(node, network, host, path, service, mode, ed, eh);
    }

    static void Transport(Map node, string network, string host = "", string path = "", string service = "",
        string mode = "", string earlyData = "", string earlyHeader = "")
    {
        var opts = new Map();
        switch (network)
        {
            case "":
            case "tcp":
            case "raw":
                if (host.Length != 0 || path.Length != 0) throw new InvalidNode("TCP 链接含未声明的传输伪装");
                return;
            case "httpupgrade":
                network = "ws";
                opts["v2ray-http-upgrade"] = true;
                goto case "ws";
            case "ws":
                Put(opts, "path", path);
                if (host.Length != 0) opts["headers"] = new Map { ["Host"] = host };
                Put(opts, "max-early-data", earlyData);
                Put(opts, "early-data-header-name", earlyHeader);
                break;
            case "grpc":
                if (host.Length != 0 || mode is not ("" or "gun") || path.Length != 0 && service.Length != 0 && path != service)
                    throw new InvalidNode("无法转换此 gRPC 传输参数");
                Put(opts, "grpc-service-name", service.Length != 0 ? service : path);
                break;
            case "http":
                if (path.Length != 0) opts["path"] = new List<object> { path };
                if (host.Length != 0) opts["headers"] = new Map { ["Host"] = SplitList(host) };
                break;
            case "h2":
                Put(opts, "path", path);
                if (host.Length != 0) opts["host"] = SplitList(host);
                break;
            case "xhttp":
                Put(opts, "path", path);
                Put(opts, "host", host);
                Put(opts, "mode", mode);
                break;
            default: throw new InvalidNode("不支持此传输类型");
        }
        node["network"] = network;
        if (opts.Count != 0) node[network + "-opts"] = opts;
    }

    static List<object> SplitList(string value) => value.Split(',').Select(s => (object)s.Trim()).ToList();

    static void ShareTls(Map node, Query query, bool always, string fallback)
    {
        string security = query.Take("security", "tls").ToLowerInvariant();
        if (security.Length == 0) security = fallback;
        security = security switch { "1" or "true" => "tls", "0" or "false" => "none", _ => security };
        Choice(security, "security", "none tls reality", true);
        bool tls = security is "tls" or "reality";
        if (always && !tls) throw new InvalidNode("此协议必须使用 TLS");
        if (!always && tls) node["tls"] = true;
        string type = Get(node, "type");
        query.Set(node, SniKey(type), "sni", "peer", "servername");
        query.Set(node, "client-fingerprint", "fp");
        query.Set(node, "skip-cert-verify", "allowInsecure", "insecure", "skip-cert-verify");
        string pin = query.Take("pinSHA256", "fingerprint");
        if (pin.Length != 0)
        {
            if (!Regex.IsMatch(pin, @"^(?:[0-9a-fA-F]{64}|(?:[0-9a-fA-F]{2}:){31}[0-9a-fA-F]{2})$"))
                throw new InvalidNode("无法转换证书指纹格式");
            node["fingerprint"] = pin;
        }
        string alpn = query.Take("alpn");
        if (alpn.Length != 0) node["alpn"] = SplitList(alpn);
        string pbk = query.Take("pbk", "publicKey");
        string sid = query.Take("sid", "shortId");
        // spiderX affects only Xray's fallback crawler; a nonempty value cannot be reproduced.
        string spider = query.Take("spx", "spiderX");
        if (spider.Length != 0 && spider != "/") throw new InvalidNode("无法转换 REALITY spiderX");
        if (security == "reality") node["reality-opts"] = new Map { ["public-key"] = pbk, ["short-id"] = sid };
        else if (pbk.Length != 0 || sid.Length != 0 || spider.Length != 0)
            throw new InvalidNode("REALITY 参数需要 REALITY 安全层");
    }

    static string SniKey(string type) => type is "vless" or "vmess" ? "servername" : "sni";

    static Map Ssr(string body, string name)
    {
        var decoded = Base64(Unescape(body));
        bool hasQuery = decoded.Contains('?');
        var query = new Query(Cut(ref decoded, '?'));
        if (hasQuery && decoded.EndsWith('/')) decoded = decoded[..^1];
        // Split from the right so a legacy unbracketed IPv6 address is preserved.
        var parts = new string[6];
        for (int i = parts.Length - 1; i > 0; i--)
        {
            int colon = decoded.LastIndexOf(':');
            if (colon < 0) throw new InvalidNode("SSR 链接字段不完整");
            parts[i] = decoded[(colon + 1)..];
            decoded = decoded[..colon];
        }
        parts[0] = decoded;
        string remarks = query.Take("remarks");
        string group = query.Take("group"); // Subscription label, not a connection setting.
        if (group.Length != 0) Base64(group);
        if (remarks.Length != 0 && name.Length == 0) name = Base64(remarks);
        var node = NewNode("ssr", parts[0], parts[1], name);
        node["protocol"] = parts[2];
        node["cipher"] = parts[3];
        node["obfs"] = parts[4];
        node["password"] = Base64(parts[5]);
        foreach (var key in new[] { "obfs-param", "protocol-param" })
        {
            string encoded = query.Take(key.Replace("-", ""));
            if (encoded.Length != 0) node[key] = Base64(encoded);
        }
        query.Done();
        return node;
    }

    static Map VmessShare(string body, string name)
    {
        string text = Base64(Unescape(body));
        Map share;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            var reader = new Reader(new List<string>());
            share = Object(reader.JsonValue(json.RootElement));
        }
        catch (JsonException) { throw new InvalidNode("VMess Base64 内容不是有效的分享对象"); }
        Only(share, "v ps add port id aid scy net type host path tls sni alpn fp", "VMess 分享对象");
        if (!share.TryGetValue("port", out var port)) throw new InvalidNode("缺少 port");
        var node = NewNode("vmess", Need(share, "add"), port, name.Length == 0 ? Get(share, "ps") : name);
        node["uuid"] = Need(share, "id");
        node["cipher"] = Get(share, "scy") is { Length: > 0 } cipher ? cipher : "auto";
        Copy(node, share, "aid", "alterId");
        string network = Get(share, "net");
        string header = Get(share, "type");
        if (header == "http" && network == "tcp") network = "http";
        else if (header is not ("" or "none" or "gun") || header == "gun" && network != "grpc")
            throw new InvalidNode("VMess 传输伪装类型不受支持");
        Transport(node, network, Get(share, "host"), Get(share, "path"));
        string tls = Get(share, "tls");
        Choice(tls, "tls", "tls none", true);
        if (tls == "tls") node["tls"] = true;
        Put(node, "servername", Get(share, "sni"));
        Put(node, "client-fingerprint", Get(share, "fp"));
        string alpn = Get(share, "alpn");
        if (alpn.Length != 0) node["alpn"] = SplitList(alpn);
        return node;
    }

    static Map ForeignNode(Map source, string type)
    {
        if (!source.TryGetValue("server_port", out var port))
        {
            if ((type is "hysteria" or "hysteria2") && source.TryGetValue("server_ports", out var ports))
                port = SingPortList(ports).First;
            else throw new InvalidNode("缺少 server_port");
        }
        return NewNode(type, Need(source, "server"), port, Get(source, "tag"));
    }

    static (int First, string Text) SingPortList(object ports) =>
        PortList(string.Join(",", Strings(ports).Select(p => Scalar(p).Replace(':', '-'))));

    static Map SingBox(Map source)
    {
        var original = Get(source, "type");
        string type = original switch
        {
            "shadowsocks" => "ss", "shadowsocksr" => "ssr", "socks" => "socks5",
            "vmess" or "vless" or "trojan" or "http" or "hysteria" or "hysteria2" or "tuic" or "anytls" or "snell" => original,
            _ => throw new InvalidNode("不支持此 sing-box 出站类型")
        };
        string specific = type switch
        {
            "ss" => "method password plugin plugin_opts udp_over_tcp multiplex network",
            "ssr" => "method password protocol protocol_param obfs obfs_param network",
            "vmess" => "uuid security alter_id global_padding authenticated_length packet_encoding transport tls multiplex network",
            "vless" => "uuid flow alter_id cipher packet_encoding transport tls multiplex network",
            "trojan" => "password transport tls multiplex network",
            "http" => "username password headers path tls",
            "socks5" => "version username password network udp_over_tcp",
            "hysteria" => "auth auth_str obfs up_mbps down_mbps recv_window_conn recv_window disable_mtu_discovery server_ports hop_interval tls network",
            "hysteria2" => "password obfs up_mbps down_mbps server_ports hop_interval tls network",
            "tuic" => "uuid password congestion_control udp_relay_mode udp_over_stream zero_rtt_handshake heartbeat tls network",
            "anytls" => "password idle_session_check_interval idle_session_timeout min_idle_session tls",
            "snell" => "psk version network",
            _ => ""
        };
        Only(source, "type tag server server_port tcp_fast_open tcp_multi_path bind_interface routing_mark " + specific,
            "sing-box 出站");
        var node = ForeignNode(source, type);
        foreach (var field in new[] { "uuid", "password", "username", "flow", "psk" }) Copy(node, source, field);
        Copy(node, source, "tcp_fast_open", "tfo");
        Copy(node, source, "tcp_multi_path", "mptcp");
        Copy(node, source, "bind_interface", "interface-name");
        Copy(node, source, "routing_mark", "routing-mark");
        if (type is "ss" or "ssr" or "vmess" or "vless" or "trojan" or "socks5" or "anytls")
        {
            string network = Get(source, "network");
            Choice(network, "network", "tcp", true);
            node["udp"] = network.Length == 0;
        }
        else if (Get(source, "network").Length != 0)
            throw new InvalidNode("无法转换出站的 TCP/UDP 限制");
        if (type is "ss" or "ssr") Copy(node, source, "method", "cipher");
        if (type == "ss")
        {
            string plugin = Get(source, "plugin");
            string opts = Get(source, "plugin_opts");
            if (plugin.Length != 0) SharePlugin(node, opts.Length == 0 ? plugin : $"{plugin};{opts}");
            else if (opts.Length != 0) throw new InvalidNode("缺少 Shadowsocks 插件");
            UdpOverTcp(node, source);
        }
        if (type == "ssr")
        {
            Copy(node, source, "protocol");
            Copy(node, source, "obfs");
            Copy(node, source, "protocol_param", "protocol-param");
            Copy(node, source, "obfs_param", "obfs-param");
        }
        if (type == "vmess")
        {
            node["cipher"] = Get(source, "security") is { Length: > 0 } cipher ? cipher : "auto";
            Copy(node, source, "alter_id", "alterId");
            Copy(node, source, "global_padding", "global-padding");
            Copy(node, source, "authenticated_length", "authenticated-length");
        }
        if (type == "vless")
        {
            Copy(node, source, "alter_id", "alterId");
            Copy(node, source, "cipher");
        }
        if (type is "vmess" or "vless")
        {
            if (source.ContainsKey("packet_encoding")) Copy(node, source, "packet_encoding", "packet-encoding");
            else if (type == "vless") node["packet-encoding"] = "xudp";
        }
        if (type == "socks5")
        {
            if (source.TryGetValue("version", out var socksVersion)) Integer(socksVersion, "SOCKS version", 5, 5);
            if (source.TryGetValue("udp_over_tcp", out var uot) &&
                (uot is Map uotMap ? Flag(uotMap, "enabled") : Boolean(uot, "udp_over_tcp")))
                throw new InvalidNode("此 SOCKS5 配置要求通过 TCP 转发 UDP，当前不支持该选项");
        }
        if (type == "http")
        {
            if (Get(source, "path").Length != 0) throw new InvalidNode("无法转换 HTTP CONNECT 路径");
            Copy(node, source, "headers");
        }
        if (type == "snell")
        {
            Copy(node, source, "version");
            if (source.TryGetValue("version", out var version) && Integer(version, "version", 1, 6) >= 3)
                node["udp"] = Get(source, "network").Length == 0;
        }
        if (type is "hysteria" or "hysteria2")
        {
            foreach (var direction in new[] { "up", "down" })
                if (source.TryGetValue(direction + "_mbps", out var speed))
                    node[direction] = $"{Integer(speed, direction + "_mbps", 1)} Mbps";
            if (source.TryGetValue("server_ports", out var ports))
                node["ports"] = SingPortList(ports).Text;
            if (source.ContainsKey("hop_interval"))
            {
                int ms = Duration(Get(source, "hop_interval"), "hop_interval");
                if (type == "hysteria2") node["hop-interval"] = $"{Seconds(ms, "hop_interval")}";
                else node["hop-interval"] = Seconds(ms, "hop_interval");
            }
        }
        if (type == "hysteria")
        {
            Copy(node, source, "auth");
            Copy(node, source, "auth_str", "auth-str");
            Copy(node, source, "obfs");
            Copy(node, source, "recv_window_conn", "recv-window-conn");
            Copy(node, source, "recv_window", "recv-window");
            Copy(node, source, "disable_mtu_discovery", "disable-mtu-discovery");
        }
        if (type == "hysteria2" && source.ContainsKey("obfs"))
        {
            var obfs = Section(source, "obfs");
            Only(obfs, "type password", "Hysteria2 混淆");
            node["obfs"] = Need(obfs, "type");
            node["obfs-password"] = Need(obfs, "password");
        }
        if (type == "tuic")
        {
            Copy(node, source, "congestion_control", "congestion-controller");
            Copy(node, source, "udp_relay_mode", "udp-relay-mode");
            Copy(node, source, "udp_over_stream", "udp-over-stream");
            Copy(node, source, "zero_rtt_handshake", "reduce-rtt");
            if (source.ContainsKey("heartbeat")) node["heartbeat-interval"] = Duration(Get(source, "heartbeat"), "heartbeat");
        }
        if (type == "anytls")
        {
            foreach (var key in new[] { "idle_session_check_interval", "idle_session_timeout" })
                if (source.ContainsKey(key)) node[key.Replace('_', '-')] = Seconds(Duration(Get(source, key), key), key);
            Copy(node, source, "min_idle_session", "min-idle-session");
        }
        if (source.ContainsKey("multiplex")) Multiplex(node, Section(source, "multiplex"));
        if (source.ContainsKey("tls")) SingTls(node, Section(source, "tls"));
        else if (ImplicitTls(type)) throw new InvalidNode("sing-box 出站缺少启用的 TLS");
        if (source.ContainsKey("transport")) ForeignTransport(node, Section(source, "transport"), false);
        return node;
    }

    static int Duration(string text, string field)
    {
        if (!Regex.IsMatch(text, @"^(?:[0-9]+(?:\.[0-9]+)?(?:ms|s|m|h))+$"))
            throw new InvalidNode($"{field} 时长格式不受支持");
        decimal total = 0;
        foreach (Match part in Regex.Matches(text, @"([0-9]+(?:\.[0-9]+)?)(ms|s|m|h)"))
        {
            if (!decimal.TryParse(part.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) ||
                value > int.MaxValue)
                throw new InvalidNode($"{field} 时长超出范围");
            decimal factor = part.Groups[2].Value switch { "h" => 3600000, "m" => 60000, "s" => 1000, _ => 1 };
            total += value * factor;
            if (total > int.MaxValue) throw new InvalidNode($"{field} 时长超出范围");
        }
        if (total != decimal.Truncate(total)) throw new InvalidNode($"{field} 无法无损转换为毫秒");
        return (int)total;
    }

    static int Seconds(int ms, string field)
    {
        if (ms % 1000 != 0) throw new InvalidNode($"{field} 无法无损转换为秒");
        return ms / 1000;
    }

    static int HopSeconds(string text)
    {
        int seconds = text.All(c=>c is >= '0' and <= '9') ? Integer(text, "hop-interval", 5) :
            Seconds(Duration(text, "hop-interval"), "hop-interval");
        return Integer(seconds, "hop-interval", 5);
    }

    static void UdpOverTcp(Map node, Map source)
    {
        if (!source.TryGetValue("udp_over_tcp", out var value)) return;
        if (value is Map opts)
        {
            Only(opts, "enabled version", "UDP over TCP");
            Copy(node, opts, "enabled", "udp-over-tcp");
            Copy(node, opts, "version", "udp-over-tcp-version");
            if (Flag(opts, "enabled") && !opts.ContainsKey("version")) node["udp-over-tcp-version"] = 2;
        }
        else
        {
            node["udp-over-tcp"] = Boolean(value, "udp_over_tcp");
            if (Flag(node, "udp-over-tcp")) node["udp-over-tcp-version"] = 2;
        }
    }

    static void Multiplex(Map node, Map settings)
    {
        Only(settings, "enabled protocol max_connections min_streams max_streams padding", "多路复用");
        if (!Flag(settings, "enabled")) return;
        var smux = new Map { ["enabled"] = true };
        foreach (var key in new[] { "protocol", "max_connections", "min_streams", "max_streams", "padding" })
            Copy(smux, settings, key, key.Replace('_', '-'));
        node["smux"] = smux;
    }

    static bool ImplicitTls(string type) => type is "trojan" or "anytls" or "hysteria" or "hysteria2" or "tuic";

    static void SingTls(Map node, Map tls)
    {
        Only(tls, "enabled server_name insecure alpn utls reality disable_sni ech", "sing-box TLS");
        string type = Get(node, "type");
        bool enabled = Flag(tls, "enabled");
        if (!enabled)
        {
            if (ImplicitTls(type) || tls.Keys.Any(k => k != "enabled"))
                throw new InvalidNode("无法转换未启用的 TLS 配置");
            return;
        }
        if (!ImplicitTls(type)) node["tls"] = true;
        Copy(node, tls, "server_name", SniKey(type));
        Copy(node, tls, "insecure", "skip-cert-verify");
        Copy(node, tls, "alpn");
        if (Flag(tls, "disable_sni"))
        {
            if (type != "tuic") throw new InvalidNode("此协议无法转换禁用 SNI 的选项");
            node["disable-sni"] = true;
        }
        if (tls.ContainsKey("utls"))
        {
            var utls = Section(tls, "utls");
            Only(utls, "enabled fingerprint", "uTLS");
            if (Flag(utls, "enabled"))
                node["client-fingerprint"] = Get(utls, "fingerprint") is { Length: > 0 } fp ? fp : "chrome";
        }
        if (tls.ContainsKey("reality"))
        {
            var reality = Section(tls, "reality");
            Only(reality, "enabled public_key short_id", "REALITY");
            if (Flag(reality, "enabled"))
            {
                if (!node.ContainsKey("client-fingerprint"))
                    throw new InvalidNode("sing-box REALITY 需要启用 uTLS");
                node["reality-opts"] = new Map { ["public-key"] = Need(reality, "public_key"), ["short-id"] = Get(reality, "short_id") };
            }
        }
        if (tls.ContainsKey("ech"))
        {
            var ech = Section(tls, "ech");
            Only(ech, "enabled", "sing-box ECH");
            if (Flag(ech, "enabled")) node["ech-opts"] = new Map { ["enable"] = true };
        }
    }

    static void ForeignTransport(Map node, Map settings, bool xray, string type = "")
    {
        if (!xray) type = Get(settings, "type");
        string typeField = xray ? "" : "type ";
        switch (type)
        {
            case "ws":
            case "httpupgrade":
                Only(settings, typeField + (xray ? "host path headers" : "host path headers max_early_data early_data_header_name"),
                    "WebSocket 传输");
                Transport(node, type, "", Get(settings, "path"));
                var ws = Section(node, "ws-opts");
                var headers = settings.TryGetValue("headers", out var wsHeaders) ? Headers(wsHeaders, false) : new Map(StringComparer.OrdinalIgnoreCase);
                if (Get(settings, "host") is { Length: > 0 } host && !headers.TryAdd("Host", host))
                    throw new InvalidNode("WebSocket Host 重复");
                if (headers.Count != 0) ws["headers"] = headers;
                Copy(ws, settings, "max_early_data", "max-early-data");
                Copy(ws, settings, "early_data_header_name", "early-data-header-name");
                if (ws.Count != 0) node["ws-opts"] = ws;
                break;
            case "grpc":
                Only(settings, typeField + (xray ? "serviceName multiMode user_agent idle_timeout initial_windows_size permit_without_stream health_check_timeout" :
                    "service_name idle_timeout ping_timeout permit_without_stream"), "gRPC 传输");
                if (Flag(settings, "multiMode") || Flag(settings, "permit_without_stream") ||
                    settings.Keys.Any(k => k is "idle_timeout" or "ping_timeout" or "initial_windows_size" or "health_check_timeout"))
                    throw new InvalidNode("无法转换 gRPC 高级参数");
                Transport(node, "grpc", service: Get(settings, xray ? "serviceName" : "service_name"));
                if (settings.ContainsKey("user_agent"))
                {
                    var grpc = Section(node, "grpc-opts");
                    Copy(grpc, settings, "user_agent", "grpc-user-agent");
                    node["grpc-opts"] = grpc;
                }
                break;
            case "h2":
            case "http":
                if (!xray && !Flag(node, "tls"))
                    throw new InvalidNode("无法把明文 sing-box HTTP 传输转换为 HTTP/2");
                Only(settings, typeField + "host path method headers", "HTTP/2 传输");
                if (settings.ContainsKey("method") && Get(settings, "method") != "GET" ||
                    Section(settings, "headers").Count != 0)
                    throw new InvalidNode("无法转换 HTTP/2 自定义方法或请求头");
                var h2 = new Map();
                if (settings.TryGetValue("host", out var hosts))
                    h2["host"] = hosts is List<object> ? Strings(hosts) : SplitList(Scalar(hosts));
                Copy(h2, settings, "path");
                node["network"] = "h2";
                if (h2.Count != 0) node["h2-opts"] = h2;
                break;
            case "xhttp":
            case "splithttp":
                Only(settings, "host path mode headers", "XHTTP 传输");
                Transport(node, "xhttp", Get(settings, "host"), Get(settings, "path"), mode: Get(settings, "mode"));
                if (settings.TryGetValue("headers", out var xhttpHeaders))
                {
                    var opts = Section(node, "xhttp-opts");
                    opts["headers"] = Headers(xhttpHeaders, false);
                    node["xhttp-opts"] = opts;
                }
                break;
            default: throw new InvalidNode("无法转换此出站传输类型");
        }
    }

    static Map Xray(Map source)
    {
        Only(source, "tag protocol settings streamSettings mux", "Xray 出站");
        string protocol = Need(source, "protocol");
        string type = protocol switch
        {
            "shadowsocks" => "ss", "socks" => "socks5",
            "vless" or "vmess" or "trojan" or "http" => protocol,
            _ => throw new InvalidNode("不支持此 Xray 出站协议")
        };
        var settings = Section(source, "settings");
        bool v2 = type is "vless" or "vmess";
        string list = v2 ? "vnext" : "servers";
        Only(settings, list, "Xray 协议设置");
        var server = Object(One(settings, list));
        if (!server.TryGetValue("port", out var port)) throw new InvalidNode("缺少 port");
        var node = NewNode(type, Need(server, "address"), port, Get(source, "tag"));
        if (type != "http") node["udp"] = true;
        if (v2)
        {
            Only(server, "address port users", "Xray 服务器");
            var user = Object(One(server, "users"));
            Only(user, type == "vless" ? "id flow encryption alterId cipher level email" : "id security alterId level email", "Xray 用户");
            node["uuid"] = Need(user, "id");
            if (type == "vless")
            {
                Copy(node, user, "flow");
                Copy(node, user, "encryption");
                Copy(node, user, "alterId");
                Copy(node, user, "cipher");
                node["packet-encoding"] = "xudp";
            }
            else
            {
                node["cipher"] = Get(user, "security") is { Length: > 0 } cipher ? cipher : "auto";
                Copy(node, user, "alterId");
            }
        }
        else if (type is "trojan" or "ss")
        {
            Only(server, type == "ss" ? "address port method password level email" : "address port password level email",
                "Xray 服务器");
            node["password"] = Need(server, "password");
            if (type == "ss") node["cipher"] = Need(server, "method");
        }
        else
        {
            Only(server, "address port users", "Xray 服务器");
            if (server.TryGetValue("users", out var users) && Array(users).Count != 0)
            {
                var user = Object(One(server, "users"));
                Only(user, "user pass level email", "Xray 认证");
                node["username"] = Need(user, "user");
                Copy(node, user, "pass", "password");
            }
        }
        if (source.ContainsKey("mux"))
        {
            var mux = Section(source, "mux");
            Only(mux, "enabled concurrency xudpConcurrency xudpProxyUDP443", "Xray Mux");
            if (Flag(mux, "enabled") ||
                mux.TryGetValue("xudpConcurrency", out var count) && Integer(count, "xudpConcurrency") != 0)
                throw new InvalidNode("无法安全转换 Xray Mux");
        }
        XrayStream(node, Section(source, "streamSettings"));
        return node;
    }

    static void XrayStream(Map node, Map stream)
    {
        string network = Get(stream, "network");
        string transport = network switch
        {
            "" or "tcp" or "raw" => stream.ContainsKey("rawSettings") ? "rawSettings" : "tcpSettings",
            "ws" or "grpc" or "http" or "httpupgrade" or "xhttp" or "splithttp" => network + "Settings",
            "h2" => "httpSettings",
            _ => throw new InvalidNode("不支持此 Xray 传输类型")
        };
        string security = Get(stream, "security");
        Choice(security, "security", "none tls reality", true);
        Only(stream, "network security sockopt " + transport +
            (security == "tls" ? " tlsSettings" : security == "reality" ? " realitySettings" : ""), "Xray 流设置");
        string type = Get(node, "type");
        if (security is "tls" or "reality")
        {
            if (!ImplicitTls(type)) node["tls"] = true;
            if (security == "tls")
            {
                var tls = Section(stream, "tlsSettings");
                Only(tls, "serverName allowInsecure alpn fingerprint", "Xray TLS");
                Copy(node, tls, "serverName", SniKey(type));
                Copy(node, tls, "allowInsecure", "skip-cert-verify");
                Copy(node, tls, "alpn");
                Copy(node, tls, "fingerprint", "client-fingerprint");
            }
            else
            {
                var reality = Section(stream, "realitySettings");
                Only(reality, "serverName fingerprint publicKey password shortId spiderX show", "Xray REALITY");
                if (Get(reality, "spiderX") is not ("" or "/"))
                    throw new InvalidNode("无法转换 REALITY spiderX");
                Copy(node, reality, "serverName", SniKey(type));
                Copy(node, reality, "fingerprint", "client-fingerprint");
                if (reality.ContainsKey("publicKey") && reality.ContainsKey("password"))
                    throw new InvalidNode("REALITY 公钥参数重复");
                node["reality-opts"] = new Map
                {
                    ["public-key"] = Need(reality, reality.ContainsKey("password") ? "password" : "publicKey"),
                    ["short-id"] = Get(reality, "shortId")
                };
            }
        }
        else if (ImplicitTls(type)) throw new InvalidNode("Xray 出站缺少 TLS");
        var sockopt = Section(stream, "sockopt");
        Only(sockopt, "tcpFastOpen mark interface dialerProxy", "Xray 套接字设置");
        if (sockopt.ContainsKey("dialerProxy")) throw new InvalidNode("不支持链式代理");
        Copy(node, sockopt, "tcpFastOpen", "tfo");
        Copy(node, sockopt, "mark", "routing-mark");
        Copy(node, sockopt, "interface", "interface-name");
        var opts = Section(stream, transport);
        if (network is "" or "tcp" or "raw")
        {
            Only(opts, "header", "Xray TCP 传输");
            var header = Section(opts, "header");
            string mode = Get(header, "type");
            if (mode == "http")
            {
                Only(header, "type request", "Xray TCP HTTP 伪装");
                var request = Section(header, "request");
                Only(request, "version method path headers", "Xray TCP HTTP 请求");
                if (Get(request, "version") is not ("" or "1.1"))
                    throw new InvalidNode("无法转换 HTTP 版本");
                var http = new Map();
                foreach (var key in new[] { "method", "path", "headers" }) Copy(http, request, key);
                node["network"] = "http";
                node["http-opts"] = http;
            }
            else
            {
                Only(header, "type", "Xray TCP 头");
                Choice(mode, "TCP header", "none", true);
            }
        }
        else ForeignTransport(node, opts, true, network);
    }
}
