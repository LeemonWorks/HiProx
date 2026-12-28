using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;
using HiProx.PhaseOne;

internal static class PortableChecks
{
    // Run against a local build of the Windows baseline, with its own YamlDotNet version.
    internal static void Windows(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var context = new AssemblyLoadContext("Windows 5.1.2");
        context.Resolving += (loader, name) =>
        {
            var dll = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(dll) ? loader.LoadFromAssemblyPath(dll) : null;
        };
        var shell = context.LoadFromAssemblyPath(Path.GetFullPath(path)).GetType("Shell", true)!;
        object Call(string name, params object[] args) =>
            shell.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;
        const string password = "HiProx-双向验证-512";
        var input = JsonNode.Parse("""
        {"Sources":[{"Name":"来源","Body":"proxies:\n- {name: 香港, type: http, server: example.org, port: 8080}\n- {name: 东京, type: socks5, server: example.net, port: 8081}",
        "Updated":"2026-12-22T12:00:00Z","Url":"https://example.org/a","Remark":"测试","Hours":12,"AutomaticTitle":"原名",
        "Integrity":{"Before":1,"Accepted":2,"Rejected":0,"Duplicates":0,"Notices":0,"PreviousUnique":1,"CurrentUnique":2,"Added":1,"Removed":0,"Protected":false},
        "Request":{"Mode":"direct","Headers":{"X-Test":"yes"}}}],
        "Favorites":["节点/来源/香港"],"NodeRemarks":{"节点/来源/东京":"备用"},"Google":"香港",
        "AutoCandidates":true,"Ui":{"Theme":"dark","Fast":160,"History":50},"Strategy":{"CooldownMinutes":21},
        "RemoteRuleSets":[{"Id":"96de4946-b84b-405e-831c-414903711611","Name":"远程","Url":"https://example.net/rules","Action":"DIRECT",
        "Enabled":true,"Updated":"2026-12-22T12:00:00Z","Rules":[{"Type":"DOMAIN","Value":"example.net","Action":"DIRECT","Enabled":true}]}],
        "StandbySelections":{"MAIN":["a"],"GOOGLE":["b"],"AI":["c"]},
        "FailedPrimaries":{"MAIN":[],"GOOGLE":["d"],"AI":["e"]},
        "SmartDns":{"Networks":{"test-network":["1.1.1.1","8.8.8.8","9.9.9.9"]}},
        "Rules":[{"Type":"PROCESS-NAME","Value":"chrome.exe","Action":"MAIN","Enabled":true},
        {"Type":"PROCESS-NAME","Value":"Safari.exe","Action":"DIRECT","Enabled":true},
        {"Type":"DOMAIN","Value":"example.org","Action":"DIRECT","Enabled":true}]}
        """)!.AsObject();
        var config = Call("VaultReadConfig", VaultCodec.Serialize(input), false);
        var windows = (byte[])Call("VaultEncrypt", Call("VaultSerialize", config), password);
        var mac = DesktopSession.ImportPortable(VaultCodec.ReadProfile(VaultCodec.Decrypt(windows, password)));
        if (mac["lines"]![1]!["alias"]!.ToString() != "备用" || mac["favorites"]![0]!.ToString() != "M1" ||
            mac["theme"]!.ToString() != "dark") throw new Exception("Windows -> Mac");
        if (mac["rules"]!["user"]![0]!["Value"]!.ToString() != "Google Chrome" ||
            mac["rules"]!["user"]![1]!["Value"]!.ToString() != "Safari") throw new Exception("process names");
        mac["active"] = "M2";
        mac["pinned"] = "M2";
        mac["routing"]!["preferred"] = "M1";
        var portable = DesktopSession.ExportPortable(VaultCodec.ReadProfile(VaultCodec.Serialize(mac)));
        var encrypted = VaultCodec.Encrypt(VaultCodec.Serialize(portable), password);
        var read = Call("VaultReadConfig", Call("VaultDecrypt", encrypted, password), false);
        var result = VaultCodec.ReadProfile((byte[])Call("VaultSerialize", read));
        foreach (var key in new[] { "StandbySelections", "FailedPrimaries", "Favorites", "NodeRemarks", "Rules", "RemoteRuleSets", "SmartDns", "AutoCandidates", "Google", "Ui", "Strategy", "Sources" })
        {
            var expected = VaultCodec.ReadProfile((byte[])Call("VaultSerialize", config))[key];
            var actual = result[key]!.DeepClone();
            if (key == "Sources")
            {
                if (expected![0]!["Body"]!.ToString() != actual[0]!["Body"]!.ToString())
                    throw new Exception("original Windows source text changed");
                foreach (var source in new[] { expected![0]!, actual[0]! })
                {
                    var parsed = SubscriptionImport.Parse(source["Body"]!.ToString());
                    source["Body"] = new JsonArray(parsed.Lines.Select(x => (JsonNode)JsonNodes.FromMap(x)).ToArray());
                }
            }
            if (!JsonNode.DeepEquals(actual, expected)) throw new Exception("Mac -> Windows " + key);
        }
        var lineType = shell.Assembly.GetType("Line", true)!;
        var lines = (System.Collections.IList)lineType.GetMethod("Build")!.Invoke(null, [read])!;
        var signature = lineType.GetField("Signature")!;
        if (!Equals(signature.GetValue(lines[1]), result["ManualPrimary"]!.ToString()) ||
            !Equals(signature.GetValue(lines[0]), result["Backup"]!.ToString()))
            throw new Exception("Windows selector signature mismatch");
        var back = DesktopSession.ImportPortable(result);
        if (back["pinned"]?.ToString() != "M2" || back["routing"]?["preferred"]?.ToString() != "M1")
            throw new Exception("signature mismatch");
        portable["unsupported"] = true;
        try { Call("VaultReadConfig", VaultCodec.Serialize(portable), false); throw new Exception("accepted unknown member"); }
        catch (TargetInvocationException error) when (error.InnerException != null) { }
        Console.WriteLine("PASS: real Windows VaultReadConfig, AES password exchange, strict members, node and preference round trip.");
    }
}
