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
        SubscriptionCompatibility();
        SubscriptionIdentity();
        SubscriptionIdentityMigration();
        SubscriptionDownloads().GetAwaiter().GetResult();
    }

    static void SubscriptionCompatibility()
    {
        var hy = Read("""
            proxies:
              - {type: hysteria2, server: hy.example, port: 443, password: test, udp: true, mport: 1000-2000, ports: 1000-2000, fingerprint: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
              - {type: hysteria2, server: hy.example, port: 443, password: test, udp: true}
              - {type: hy2, server: hy.example, port: 443, password: test, mport: 3000-4000}
            """, 3);
        Equal(hy[0], "ports", "1000-2000");
        Equal(hy[0], "fingerprint", new string('a',64));
        Equal(hy[2], "ports", "3000-4000");
        Check(!hy[1].ContainsKey("ports") && !hy[0].ContainsKey("mport"), "Hysteria2 端口别名");
        var rejected = new List<string>();
        Check(ImportCodec.Parse("""
            proxies:
              - {type: hysteria2, server: hy.example, port: 443, password: test, udp: false}
              - {type: hysteria2, server: hy.example, port: 443, password: test, ports: 1000-2000, mport: 3000-4000}
              - {type: hysteria2, server: hy.example, port: 443, password: test, mport: 0-65536}
            """, rejected).Count == 0 && rejected.Count == 3, "Hysteria2 冲突或非法选项");
        var nodes = Read($$"""
            profile-title: Example Provider
            proxies:
              - {name: 多宝, type: vless, server: vl.example, port: 443, uuid: {{Id}}, alterId: 0, cipher: auto, encryption: none}
            """, 1);
        Check(!nodes[0].ContainsKey("alterId") && !nodes[0].ContainsKey("cipher") && !nodes[0].ContainsKey("encryption"),
            "VLESS 导出器的默认字段不写入内核配置");
        Read($"vless://{Id}@vl.example:443?alterId=0&cipher=auto&encryption=none&global-padding=false", 1);
        var errors = new List<string>();
        nodes = ImportCodec.Parse($"""
            vless://{Id}@vl.example:443?alterId=1
            vless://{Id}@vl.example:443?cipher=aes-128-gcm
            vless://{Id}@vl.example:443?aid=0&alterId=0
            vless://{Id}@vl.example:443?alterId=0&detour=unsafe
            vless://{Id}@vl.example:443?authenticated-length=true
            """, errors);
        Check(nodes.Count == 0 && errors.Count == 5, "VLESS 非默认字段、重复字段及链式依赖仍然拒绝");
    }

    static void SubscriptionIdentity()
    {
        var previous = new Source("旧名", "https://provider.example/list", """
            proxies:
              - {type: vless, name: 旧节点, server: VL.EXAMPLE, port: 443, uuid: 00000000-0000-4000-8000-000000000001, tls: true, network: ws, ws-opts: {path: /ws, headers: {Host: cdn.example, X-Test: sample}}}
              - {type: socks5, name: 备用, server: p.example, port: 1080}
            """, default);
        var fresh = previous with { Name = "新名", Body = """
            proxies:
              - {type: vless, name: 新节点, server: vl.example, port: 443, uuid: 00000000-0000-4000-8000-000000000001, tls: true, network: ws, ws-opts: {headers: {x-test: sample, host: cdn.example}, path: /ws}}
              - {type: vless, name: 副本, server: vl.example, port: 443, uuid: 00000000-0000-4000-8000-000000000001, tls: true, network: ws, ws-opts: {headers: {x-test: sample, host: cdn.example}, path: /ws}}
            """ };
        var oldPref = new Pref { Sources = { previous } };
        var old = Line.Build(oldPref);
        var next = new Pref { Sources = { fresh }, Favorites = { "节点/旧名/旧节点" } };
        var lines = Line.Build(next);
        Check(old[0].Signature == lines[0].Signature && old[0].LegacySignature != lines[0].LegacySignature,
            "嵌套映射与头字段顺序、大小写不影响连接签名");
        var record = new StabilityRecord { LastSeen = DateTime.UtcNow };
        var journal = new Dictionary<string, StabilityRecord> { [old[0].LegacySignature] = record };
        NodeIdentity.InheritJournal(journal, old.Concat(lines));
        Check(ReferenceEquals(journal[lines[0].Signature], record), "迁移旧线路历史");
        oldPref.Last = old[0].LegacySignature;
        Check(Line.Build(oldPref)[0].Signature == oldPref.Last, "迁移旧线路选择");
        var stats = SubscriptionIntegrity.Compare(old, lines, 1);
        Check(stats is { Before: 2, Accepted: 2, Duplicates: 1, Removed: 1, Rejected: 1, Protected: true },
            "重复节点不会掩盖异常突降");
        Check(SubscriptionIntegrity.Compare(old, Array.Empty<Line>(), 0).Protected &&
              !SubscriptionIntegrity.Compare(Array.Empty<Line>(), lines, 0).Protected, "清空缓存应受保护；首次导入无历史基线");
        SubscriptionIntegrity.InheritLabels(next, old, lines.Take(1));
        Check(next.Favorites.Single() == "节点/新名/新节点", "收藏继承到唯一的改名线路");
        var changed = fresh with { Body = fresh.Body.Replace("path: /ws", "path: /different") };
        Check(Line.Build(new() { Sources = { changed } })[0].Signature != old[0].Signature,
            "传输值变化不会被视为重复");
    }

    static void SubscriptionIdentityMigration()
    {
        var previous = new Source("订阅", "https://rename.example/list", """
            proxies:
              - {type: http, name: 香港01, server: hk.example, port: 8080}
              - {type: http, name: 日本01, server: jp.example, port: 8080}
            """, default);
        var fresh = previous with { Body = """
            proxies:
              - {type: http, name: 香港A, server: hk.example, port: 8080}
              - {type: http, name: 日本A, server: jp.example, port: 8080}
            """ };
        var old = Line.Build(new Pref { Sources = { previous } });
        var lines = Line.Build(new Pref { Sources = { fresh } });
        var pref = new Pref
        {
            Favorites = { "节点/订阅/香港01" },
            Exclude = { "节点/订阅/日本01", "协议/socks5" },
            Last = old[0].Signature,
            Backup = old[1].Signature,
            Selections = { ["MAIN"] = old[0].Signature }
        };
        pref.NodeRemarks["节点/订阅/香港01"] = "专线";
        SubscriptionIntegrity.InheritLabels(pref, old, lines);
        Check(pref.Favorites.SequenceEqual(new[] { "节点/订阅/香港A" }) &&
              pref.Exclude.SequenceEqual(new[] { "节点/订阅/日本A", "协议/socks5" }) &&
              pref.NodeRemarks.TryGetValue("节点/订阅/香港A", out var alias) && alias == "专线" &&
              pref.NodeRemarks.Count == 1,
            "远程改名迁移备注、收藏与节点排除");
        Check(pref.Last == old[0].Signature && pref.Backup == old[1].Signature &&
              pref.Selections["MAIN"] == old[0].Signature &&
              lines.Single(x => x.Signature == pref.Last).Name == "香港A" &&
              lines.Single(x => x.Signature == pref.Backup).Name == "日本A",
            "主备与已选线路仍指向同一连接签名");

        var a = new Source("交换", "", """
            proxies:
              - {type: http, name: X, server: a.example, port: 8080}
              - {type: http, name: Y, server: b.example, port: 8080}
            """, default);
        var b = a with { Body = """
            proxies:
              - {type: http, name: Y, server: a.example, port: 8080}
              - {type: http, name: X, server: b.example, port: 8080}
            """ };
        var oldSwap = Line.Build(new Pref { Sources = { a } });
        var newSwap = Line.Build(new Pref { Sources = { b } });
        var swap = new Pref { Favorites = { "节点/交换/X" }, Exclude = { "节点/交换/Y" } };
        swap.NodeRemarks["节点/交换/X"] = "甲";
        SubscriptionIntegrity.InheritLabels(swap, oldSwap, newSwap);
        Check(swap.Favorites.SequenceEqual(new[] { "节点/交换/Y" }) &&
              swap.Exclude.SequenceEqual(new[] { "节点/交换/X" }) &&
              swap.NodeRemarks.TryGetValue("节点/交换/Y", out var moved) && moved == "甲" &&
              swap.NodeRemarks.Count == 1,
            "换名时一次映射随连接签名迁移");
        Check(newSwap.Single(x => x.Name == "Y").Signature == oldSwap.Single(x => x.Name == "X").Signature,
            "换名后名称仍对应原来的连接签名");

        var replaced = a with { Body = a.Body.Replace("a.example", "replacement.example") };
        var stale = new Pref { Favorites = { "节点/交换/X" }, Exclude = { "节点/交换/X" } };
        stale.NodeRemarks["节点/交换/X"] = "旧线路";
        SubscriptionIntegrity.InheritLabels(stale, oldSwap, Line.Build(new Pref { Sources = { replaced } }));
        Check(stale.NodeRemarks.Count == 0 && stale.Favorites.Count == 0 && stale.Exclude.Count == 0,
            "同名新连接不继承旧备注、收藏或排除");

        var mixed = new Source("同名", "", """
            proxies:
              - {type: http, name: 同名, server: c.example, port: 8080}
              - {type: http, name: 同名, server: c.example, port: 8081}
            """, default);
        var renamed = mixed with { Body = """
            proxies:
              - {type: http, name: 甲, server: c.example, port: 8080}
              - {type: http, name: 乙, server: c.example, port: 8081}
            """ };
        var ambiguous = new Pref { Favorites = { "节点/同名/同名" } };
        ambiguous.NodeRemarks["节点/同名/同名"] = "共用";
        SubscriptionIntegrity.InheritLabels(ambiguous, Line.Build(new Pref { Sources = { mixed } }),
            Line.Build(new Pref { Sources = { renamed } }));
        Check(ambiguous.Favorites.SequenceEqual(new[] { "节点/同名/同名" }) &&
              ambiguous.NodeRemarks.TryGetValue("节点/同名/同名", out var shared) && shared == "共用",
            "同名不同配置时不迁移备注与收藏");

        var local = new Source("本地", "", """
            proxies:
              - {type: http, name: 旧, server: e.example, port: 8080}
              - {type: http, name: 邻, server: f.example, port: 8080}
            """, default);
        var edited = local with { Body = """
            proxies:
              - {type: http, name: 新, server: e.example, port: 8080}
              - {type: http, name: 邻, server: f.example, port: 8080}
            """ };
        var liveLines = Line.Build(new Pref { Sources = { local } });
        var nextLines = Line.Build(new Pref { Sources = { edited } });
        var edit = new Pref { Favorites = { "节点/本地/旧" }, Exclude = { "节点/本地/旧" } };
        edit.NodeRemarks["节点/本地/旧"] = "手工";
        SubscriptionIntegrity.InheritLabel(edit, liveLines[0], nextLines[0], nextLines);
        Check(edit.Favorites.SequenceEqual(new[] { "节点/本地/新" }) &&
              edit.Exclude.SequenceEqual(new[] { "节点/本地/新" }) &&
              edit.NodeRemarks.TryGetValue("节点/本地/新", out var manual) && manual == "手工" &&
              edit.NodeRemarks.Count == 1,
            "本地编辑改名迁移备注、收藏与节点排除");
        var duplicate = local with { Body = """
            proxies:
              - {type: http, name: 旧2, server: e.example, port: 8080}
              - {type: http, name: 旧2, server: f.example, port: 8080}
            """ };
        var duplicateLines = Line.Build(new Pref { Sources = { duplicate } });
        var collide = new Pref { Favorites = { "节点/本地/旧" } };
        SubscriptionIntegrity.InheritLabel(collide, liveLines[0], duplicateLines[0], duplicateLines);
        Check(collide.Favorites.SequenceEqual(new[] { "节点/本地/旧" }),
            "改名与其他线路同名时保留原标签");


    }

    sealed class SubscriptionHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request));
    }

    static async Task SubscriptionDownloads()
    {
        var original = new Source("", "https://provider.example/list?token=secret-marker", "", default) { Remark = "手工备注" };
        var origin = new Uri(original.Url);
        Check(SubscriptionNames.Resolve(origin, "base64:" + B64("测试供应商"), "file.yaml", "", "", "").Name == "测试供应商",
            "优先使用 Base64 标题");
        Check(SubscriptionNames.Resolve(origin, original.Url, "name.yaml", "", "", "metadata").Name == "name",
            "拒绝 URL 标题并回退到文件名");
        Check(SubscriptionNames.Resolve(origin, "secret-marker", "", "", "", "Metadata").Name == "Metadata" &&
              SubscriptionNames.Resolve(origin, "", "", "", "", "").Name == origin.Host, "标题不回显订阅密钥");
        Check(SubscriptionNames.Resolve(origin, "", "", "", "", "cdn-marker",
            new Uri("https://cdn.example/file?k=cdn-marker")).Name == origin.Host, "标题不回显跳转地址中的密钥");

        var attempts = new List<(int Port, string Agent)>();
        var fetched = await SubscriptionDownload.Fetch(original, 7890, handlerFactory: port => new SubscriptionHandler(request =>
        {
            string agent = request.Headers.GetValues("User-Agent").Single();
            attempts.Add((port, agent));
            if (port == 0) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(agent == "mihomo"
                    ? "profile-title: Metadata\nproxies: [{type: http, server: node.example, port: 8080}]"
                    : "<html>请使用其他客户端</html>")
            };
        }));
        Check(attempts.SequenceEqual(new[] { (0, "clash-verge/2.5.10"), (0, "clash-verge/2.5.10"),
            (7890, "clash-verge/2.5.10"), (7890, "mihomo") }) &&
            fetched is { Name: "Metadata", Remark: "手工备注", DetectedAgent: "mihomo" },
            "重试、直连回退、自动 UA 和备注继承");
        int sticky = 0;
        await SubscriptionDownload.Fetch(fetched, 0, handlerFactory: _ => new SubscriptionHandler(request =>
        {
            sticky++;
            Check(request.Headers.GetValues("User-Agent").Single() == "mihomo", "优先使用该订阅已成功的 UA");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fetched.Body) };
        }));
        Check(sticky == 1, "已有 UA 不重复探测");

        var settings = new SubscriptionRequest
        {
            Mode = "direct", UserAgent = "custom", Headers = new() { ["X-Test"] = "custom", ["Authorization"] = "Bearer demo" }
        };
        int hops = 0;
        HttpMessageHandler Redirect(int port) => new SubscriptionHandler(request =>
        {
            Check(port == 0, "仅直连模式不走本地代理");
            hops++;
            if (hops == 1)
            {
                Check(request.Headers.Contains("Authorization") && request.Headers.Contains("X-Test") &&
                    request.Headers.GetValues("User-Agent").Single() == "custom", "初始请求使用自定义请求头");
                return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new("https://cdn.example/file") } };
            }
            Check(!request.Headers.Contains("Authorization") && !request.Headers.Contains("X-Test") &&
                request.Headers.GetValues("User-Agent").Single() != "custom" && request.RequestUri.Query == "",
                "跨源不转发自定义请求头、UA 或原始查询参数");
            if (hops == 2)
                return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new("https://provider.example/new") } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("http://node.example:8080") };
        });
        try
        {
            await SubscriptionDownload.Fetch(original with { Request = settings }, 7890, handlerFactory: Redirect);
            Check(false, "默认阻止跨源跳转");
        }
        catch (InvalidDataException e) { Check(hops == 1 && e.Message.Contains("跨源"), "跨源默认阻止"); }
        hops = 0;
        await SubscriptionDownload.Fetch(original with { Request = settings with { CrossOrigin = true } }, 7890, handlerFactory: Redirect);
        Check(hops == 3, "跳回原始域也不恢复凭据");

        try
        {
            (settings with { Headers = new() { ["X-Test"] = "value\r\nInjected: 1" } }).Validate();
            Check(false, "带换行的请求头应被拒绝");
        }
        catch (InvalidDataException) { }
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
