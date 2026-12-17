static class ImportCases
{
    const string Id = "00000000-0000-4000-8000-000000000001";
    const string PublicKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    public static void Run()
    {
        Clash();
        Read("""{"proxies":[{"type":"wireguard","name":"WG","server":"example.invalid","port":51820,"ip":"10.0.0.2","private-key":"AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQE=","public-key":"AgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgI=","reserved":[1,2,3],"udp":true}]}""",1);
        Links();
        Outbounds();
        Rejections();
        Limits();
    }

    static void Clash()
    {
        var nodes = Read("""
            # 示例订阅
            proxies:
              - {name: 第一个, type: ss, server: ss.example, port: 8388, cipher: aes-128-gcm, password: 0007, udp: true}
              - name: WS
                type: vmess
                server: vm.example
                port: "443"
                uuid: 00000000-0000-4000-8000-000000000001
                alterId: 0
                cipher: auto
                network: ws
                tls: true
                servername: tls.example
                alpn: [h2, http/1.1]
                ws-opts:
                  path: /socket
                  headers: {Host: cdn.example, X-Number: 0008}
            proxy-groups: [{name: unused, type: select, proxies: [第一个, WS]}]
            """, 2);
        Equal(nodes[0], "password", "0007");
        Equal(nodes[0], "udp", true);
        Equal(nodes[1], "servername", "tls.example");
        Equal(Nested(Nested(nodes[1], "ws-opts"), "headers"), "X-Number", "0008");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(nodes));
        Check(json.RootElement[1].GetProperty("ws-opts").GetProperty("headers").GetProperty("Host").GetString()
            == "cdn.example", "嵌套字段可直接 JSON 序列化");
        Read("""{"type":"http","server":"proxy.example","port":8080}""", 1);
        Read("""[{"type":"socks5","server":"proxy.example","port":1080}]""", 1);
        Read("""{"proxies":[{"type":"http","server":"proxy.example","port":8080}]}""", 1);
        Read("type: http\nserver: proxy.example\nport: 8080", 1);
        Read("""
            ---
            - {type: http, server: proxy.example, port: 8080}
            ---
            - {type: socks5, server: proxy.example, port: 1080}
            """, 2);
    }

    static void Links()
    {
        string raw = string.Join("\r\n", new[]
        {
            "# 混合链接",
            $"ss://{B64("aes-128-gcm:p@ss")}@ss.example:8388/?plugin=obfs-local%3Bobfs%3Dhttp%3Bobfs-host%3Dcdn.example#SS",
            $"ss://{B64("aes-256-gcm:literal%25@s2.example:8388")}#legacy",
            $"ssr://{B64($"ssr.example:443:auth_aes128_md5:aes-128-ctr:tls1.2_ticket_auth:{B64("ssr-pass")}/?remarks={B64("SSR")}&obfsparam={B64("cdn.example")}")}",
            $"vmess://{B64(JsonSerializer.Serialize(new { ps = "VMess", add = "vm.example", port = 443,
                id = Id, aid = 0, net = "ws", host = "cdn.example", path = "/ws", tls = "tls", sni = "tls.example" }))}",
            $"vless://{Id}@vl.example:443?encryption=none&security=reality&type=tcp&flow=xtls-rprx-vision&sni=tls.example&fp=chrome&pbk={PublicKey}&sid=0001#REALITY",
            $"vless://{Id}@vl.example:443?security=tls&type=ws&path=%2Fws&host=cdn.example&ed=2048&eh=Sec-WebSocket-Protocol",
            $"vless://{Id}@vl.example:443?security=tls&type=grpc&serviceName=proxy&alpn=h2",
            "trojan://pw%3Aexample@tr.example:443?type=ws&path=%2Ftrojan&sni=tls.example&allowInsecure=1",
            "hy2://fake%3Aauth@hy2.example:443,5000-5003/?obfs=salamander&obfs-password=demo&sni=tls.example",
            "hysteria://hy.example:443?protocol=udp&auth=example&upmbps=10&downmbps=30",
            $"tuic://{Id}:demo@tu.example:443?congestion_control=bbr&udp_relay_mode=quic&alpn=h3",
            "anytls://demo@a.example:443?sni=tls.example",
            "socks5://demo:pass@[2001:db8::1]:1080#SOCKS",
            "http://demo:pass@p.example:8080",
            "https://demo:pass@p.example:8443?sni=tls.example",
            "snell://demo@s.example:443?version=4&obfs=http&obfs-host=cdn.example"
        });
        var nodes = Read(raw, 16);
        Equal(nodes[0], "password", "p@ss");
        Equal(Nested(nodes[0], "plugin-opts"), "mode", "http");
        Equal(nodes[1], "password", "literal%25");
        Equal(nodes[2], "name", "SSR");
        Equal(nodes[3], "servername", "tls.example");
        Equal(Nested(nodes[4], "reality-opts"), "short-id", "0001");
        Equal(Nested(nodes[5], "ws-opts"), "max-early-data", 2048);
        Equal(Nested(nodes[6], "grpc-opts"), "grpc-service-name", "proxy");
        Equal(nodes[7], "skip-cert-verify", true);
        Equal(nodes[8], "ports", "443,5000-5003");
        Equal(nodes[9], "auth-str", "example");
        Equal(nodes[10], "udp-relay-mode", "quic");
        Equal(nodes[12], "server", "2001:db8::1");
        Equal(nodes[14], "tls", true);
        Equal(nodes[15], "version", 4);

        string encoded = B64(raw);
        Read(encoded, 16);
        Read(encoded.Insert(72, "\r\n"), 16);
        Read("""["socks5://proxy.example:1080", "http://proxy.example:8888"]""", 2);
        Read("ss://YWVzLTEyOC1nY206cHc=@ss.example:8388", 1);
        Read("hy2://demo@hy.example", 1);
        var explicitTimeout=Read("proxies: [{name: QUIC, type: hysteria2, server: hy.example, port: 443, password: demo, handshake-timeout: 7}]",1);
        Equal(explicitTimeout[0],"handshake-timeout",7);
    }

    static void Outbounds()
    {
        var nodes = Read($$$$"""
            {"outbounds":[
              {"type":"vless","tag":"sing-box","server":"vl.example","server_port":443,"uuid":"{{{{Id}}}}",
               "tls":{"enabled":true,"server_name":"tls.example","utls":{"enabled":true,"fingerprint":"chrome"},
                      "reality":{"enabled":true,"public_key":"{{{{PublicKey}}}}","short_id":"0001"}},
               "transport":{"type":"ws","path":"/socket","headers":{"Host":"cdn.example"},"max_early_data":100}},
              {"type":"hysteria2","server":"hy.example","server_ports":["5000:5100"],"hop_interval":"30s",
               "password":"demo","tls":{"enabled":true},"obfs":{"type":"salamander","password":"demo-obfs"}},
              {"type":"tuic","server":"tu.example","server_port":443,"uuid":"{{{{Id}}}}","password":"demo",
               "heartbeat":"1.5s","tls":{"enabled":true,"alpn":["h3"]}},
              {"protocol":"vless","tag":"Xray","settings":{"vnext":[{"address":"x.example","port":443,
               "users":[{"id":"{{{{Id}}}}","encryption":"none"}]}]},"streamSettings":{"network":"grpc","security":"tls",
               "tlsSettings":{"serverName":"tls.example","fingerprint":"chrome","alpn":["h2"]},
               "grpcSettings":{"serviceName":"example"}},"mux":{"enabled":false}},
              {"protocol":"shadowsocks","settings":{"servers":[{"address":"ss.example","port":8388,"method":"aes-128-gcm","password":"demo"}]}}
            ]}
            """, 5);
        Equal(nodes[0], "name", "sing-box");
        Equal(Nested(nodes[0], "reality-opts"), "public-key", PublicKey);
        Equal(Nested(nodes[0], "ws-opts"), "max-early-data", 100);
        Equal(nodes[1], "port", 5000);
        Equal(nodes[1], "ports", "5000-5100");
        Equal(nodes[1], "hop-interval", "30");
        Equal(nodes[2], "heartbeat-interval", 1500);
        Equal(nodes[3], "client-fingerprint", "chrome");
        Equal(Nested(nodes[3], "grpc-opts"), "grpc-service-name", "example");
        Equal(nodes[4], "cipher", "aes-128-gcm");
    }

    static void Rejections()
    {
        const string secret = "example-private-marker";
        var errors = new List<string> { "既有诊断" };
        var nodes = ImportCodec.Parse($"""
            trojan://{secret}@bad.example:443?unknown={secret}
            http://p.example/subscription
            https://p.example
            ss://{secret}@bad.example:8388
            socks5://demo:%FF@bad.example:1080
            vless://{Id}@bad.example:443?security=reality&sni=tls.example
            http://p.example:8080
            """, errors);
        Check(nodes.Count == 1 && errors.Count == 7, "混合链接中保留有效项和既有诊断");
        Check(errors[1].Contains("第 1 行") && errors[6].Contains("第 6 行"), "链接错误定位到行");
        Check(errors.All(e => !e.Contains(secret) && !e.Contains("bad.example")), "诊断不含输入凭据和地址");

        errors.Clear();
        nodes = ImportCodec.Parse("""
            proxies:
              - &node {type: http, server: p.example, port: 8080}
              - *node
              - {type: http, server: p.example, port: 8080, dialer-proxy: upstream}
              - {type: http, server: p.example, port: 8080, tls: true, certificate: local.pem, private-key: local.key}
              - {type: http, server: p.example, port: 8080, port: 82}
              - {type: http, server: p.example, port: 8080, headers: {7: x}}
              - {type: http, server: p.example, port: 8080, headers: {"7": x}}
              - {type: snell, server: p.example, port: 2020}
              - {type: ss, server: p.example, port: 8388, cipher: aes-128-gcm, password: demo, plugin: external}
            """, errors);
        Check(nodes.Count == 2 && errors.Count == 7, "YAML 节点独立校验");
        Check(errors[0].Contains("第 2 项") && errors[1].Contains("链式") && errors[2].Contains("文件"),
            "YAML 别名、链式和文件依赖定位");

        errors.Clear();
        nodes = ImportCodec.Parse("""
            {"outbounds":[
              {"type":"selector","outbounds":["remote"]},
              {"type":"socks","server":"p.example","server_port":1080,"detour":"remote"},
              {"protocol":"socks","settings":{"servers":[{"address":"p.example","port":1080},{"address":"q.example","port":1080}]}},
              {"protocol":"http","settings":{"servers":[{"address":"p.example","port":8080}]},"streamSettings":{"sockopt":{"dialerProxy":"remote"}}},
              {"type":"socks","server":"p.example","server_port":1080}
            ]}
            """, errors);
        Check(nodes.Count == 1 && errors.Count == 4, "出站不能丢弃依赖或多服务器配置");
        Check(errors[2].Contains("第 3 项") && errors[3].Contains("链式"), "出站错误位置");
    }

    static void Limits()
    {
        var errors = new List<string>();
        string wrapped = "http://proxy.example:8080";
        for (int i = 0; i < 5; i++) wrapped = B64(wrapped);
        Check(ImportCodec.Parse(wrapped, errors).Count == 0 && errors.Count == 1 && errors[0].Contains("嵌套"),
            "Base64 深度上限");
        errors.Clear();
        Check(ImportCodec.Parse(new string('x', 8_000_001), errors).Count == 0 &&
            errors.Count == 1 && errors[0].Contains("大小"), "文本大小上限");
        errors.Clear();
        Check(ImportCodec.Parse(new string('[', 30) + "0" + new string(']', 30), errors).Count == 0 &&
            errors.Count == 1, "结构深度上限");
        errors.Clear();
        string deep = new string('[', 30) + "0" + new string(']', 30);
        Check(ImportCodec.Parse($"[{{\"type\":\"http\",\"server\":\"proxy.example\",\"port\":8080}},{deep}]", errors).Count == 1 &&
            errors.Count == 1, "深层异常项不影响有效兄弟项");
        errors.Clear();
        Check(ImportCodec.Parse(string.Concat(Enumerable.Repeat("http://proxy.example:8080\n", 4097)), errors).Count == 4096 &&
            errors.Count == 1 && errors[0].Contains("条目数"), "条目上限保留此前节点");
    }

    static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static List<Map> Read(string text, int count)
    {
        var errors = new List<string>();
        var nodes = ImportCodec.Parse(text, errors);
        Check(nodes.Count == count && errors.Count == 0,
            $"预期 {count} 个节点，得到 {nodes.Count} 个；{string.Join("；", errors)}");
        foreach (var node in nodes)
            Check(node["name"] is string && node["type"] is string && node["server"] is string &&
                node["port"] is int port && port is >= 1 and <= 65535, "输出节点的基础字段");
        return nodes;
    }

    static Map Nested(Map node, string key) => (Map)node[key];

    static void Equal(Map node, string key, object expected) =>
        Check(node.TryGetValue(key, out var value) && Equals(value, expected), $"字段 {key} 不符合预期");

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("导入离线用例失败：" + message);
    }
}
