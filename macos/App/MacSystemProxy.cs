using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Foundation;
using ObjCRuntime;

namespace HiProx.PhaseOne;

// Only the loopback proxy fields owned by this application are changed.
internal sealed class MacSystemProxy(IProfileStore journal, string coreExecutable) : ISystemProxy
{
    private const string BrokerLease = "/Library/PrivilegedHelperTools/com.leemonworks.hiprox.tun.proxy.plist";
    private const string Sc = "/System/Library/Frameworks/SystemConfiguration.framework/SystemConfiguration";
    private const string Cf = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private static readonly string[] Fields = ["HTTPEnable", "HTTPProxy", "HTTPPort", "HTTPSEnable", "HTTPSProxy", "HTTPSPort"];
    private sealed record Service(string Id, nint Proxy, NSDictionary Configuration, bool Enabled);

    private static bool Automatic(NSDictionary configuration)
    {
        foreach (var name in new[] { "ProxyAutoConfigEnable", "ProxyAutoDiscoveryEnable" })
        {
            using var key = new NSString(name);
            if (configuration.ObjectForKey(key) is NSNumber value && value.Int32Value != 0) return true;
        }
        return false;
    }

    [DllImport(Sc)] private static extern nint SCDynamicStoreCopyProxies(nint store);

    public bool Owns(int port)
    {
        var handle = SCDynamicStoreCopyProxies(0);
        if (handle == 0) throw new IOException("无法读取系统代理状态");
        using var snapshot = Runtime.GetNSObject<NSDictionary>((NativeHandle)handle, true);
        return snapshot != null && !Automatic(snapshot) && JsonNode.DeepEquals(Read(snapshot), Desired(port));
    }

    public Task SetAsync(int port) => SetAsync(port, allowServiceApproval: false);

    public async Task SetAsync(int port, bool allowServiceApproval)
    {
        if (port is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var supportsBroker = CoreProcess.SupportsTunBroker(coreExecutable);
        var heldByBroker = File.Exists(BrokerLease);
        if (heldByBroker && Owns(port)) return;
        if (heldByBroker || supportsBroker && await Task.Run(() => Journal().Count == 0).ConfigureAwait(false))
        {
            if (await CoreProcess.TryChangeProxyThroughBrokerAsync(coreExecutable, port).ConfigureAwait(false)) return;
            if (heldByBroker || File.Exists(BrokerLease))
                throw new IOException("本机代理由网络服务接管，请先恢复该服务的代理设置。");
            if (!allowServiceApproval)
                throw new IOException("请手动开启系统代理，并完成本版本的首次网络服务授权。");

            await CoreProcess.AuthorizeNetworkServiceAsync(coreExecutable, CancellationToken.None).ConfigureAwait(false);
            if (await CoreProcess.TryChangeProxyThroughBrokerAsync(coreExecutable, port).ConfigureAwait(false)) return;
            throw new IOException("无法连接已授权的网络服务，系统代理未开启。");
        }
        if (supportsBroker && allowServiceApproval)
            throw new IOException("请先在诊断页修复连接，恢复旧版的系统代理设置。");
        await SetWithSystemAuthorizationAsync(port).ConfigureAwait(false);
    }

    private Task SetWithSystemAuthorizationAsync(int port) => Task.Run(() =>
    {
        var applied = Desired(port);
        Change((prefs, services) =>
        {
            var old = Journal();
            var entries = new JsonArray();
            var changes = new List<(Service Service, JsonObject Previous)>();
            foreach (var service in services)
            {
                if (!service.Enabled) continue;
                if (Automatic(service.Configuration)) throw new IOException("系统正在使用 PAC 或自动代理发现，请先关闭后再试。");
                var previous = Read(service.Configuration);
                var lease = old.FirstOrDefault(x => x?["service"]?.GetValue<string>() == service.Id);
                if (lease is not null && !JsonNode.DeepEquals(previous, lease["applied"]))
                    throw new IOException("系统代理已由其他应用更改");
                entries.Add((JsonNode)new JsonObject
                {
                    ["service"] = service.Id,
                    ["before"] = lease?["before"]?.DeepClone() ?? previous,
                    ["applied"] = applied.DeepClone()
                });
                if (!JsonNode.DeepEquals(previous, applied)) changes.Add((service, previous));
            }
            if (entries.Count == 0) throw new IOException("未找到可配置的网络服务");
            foreach (var lease in old)
                if (lease is not null && !entries.Any(entry =>
                    entry?["service"]?.GetValue<string>() == lease["service"]?.GetValue<string>()))
                    entries.Add(lease.DeepClone());
            foreach (var (service, _) in changes) Write(service, applied);
            if (!JsonNode.DeepEquals(entries, old)) journal.Save(new JsonObject { ["services"] = entries });
            if (changes.Count == 0) return;
            if (SCPreferencesCommitChanges(prefs) == 0)
            {
                journal.Save(new JsonObject { ["services"] = old.DeepClone() });
                throw new IOException("系统代理设置未获授权或提交失败。");
            }
            if (SCPreferencesApplyChanges(prefs) == 0)
            {
                // Only a committed change needs a second write to restore the previous values.
                foreach (var (service, previous) in changes) Write(service, previous);
                Commit(prefs);
                journal.Save(new JsonObject { ["services"] = old.DeepClone() });
                throw new IOException("系统代理未能生效，已恢复此前设置。");
            }
        });
    });

    public async Task RestoreAsync()
    {
        if (File.Exists(BrokerLease))
        {
            if (!await CoreProcess.TryChangeProxyThroughBrokerAsync(coreExecutable, null).ConfigureAwait(false))
                throw new IOException("无法连接管理系统代理的网络服务，请先恢复该服务或按原设置还原代理。");
            return;
        }
        await RestoreWithSystemAuthorizationAsync().ConfigureAwait(false);
    }

    private Task RestoreWithSystemAuthorizationAsync() => Task.Run(() =>
    {
        var entries = Journal();
        if (entries.Count == 0) return;
        Change((prefs, services) =>
        {
            var changed = false;
            foreach (var service in services)
            {
                var entry = entries.FirstOrDefault(x => x?["service"]?.GetValue<string>() == service.Id);
                if (entry is null || !JsonNode.DeepEquals(Read(service.Configuration), entry["applied"]) ||
                    JsonNode.DeepEquals(entry["applied"], entry["before"])) continue;
                Write(service, entry["before"]!.AsObject());
                changed = true;
            }
            if (changed) Commit(prefs);
            var remaining = new JsonArray();
            foreach (var entry in entries)
                if (entry is not null && !services.Any(s => s.Id == entry["service"]?.GetValue<string>()))
                    remaining.Add(entry.DeepClone());
            journal.Save(new JsonObject { ["services"] = remaining });
        });
    });

    private JsonArray Journal() => journal.Load()?["services"]?.AsArray() ?? new JsonArray();

    private static JsonObject Desired(int port) => new()
    {
        ["HTTPEnable"] = 1, ["HTTPProxy"] = "127.0.0.1", ["HTTPPort"] = port,
        ["HTTPSEnable"] = 1, ["HTTPSProxy"] = "127.0.0.1", ["HTTPSPort"] = port
    };

    private static JsonObject Read(NSDictionary values)
    {
        var result = new JsonObject();
        foreach (var name in Fields)
        {
            using var key = new NSString(name);
            var value = values.ObjectForKey(key);
            result[name] = value switch
            {
                null => null,
                NSNumber number => JsonValue.Create(number.Int32Value),
                NSString address => JsonValue.Create(address.ToString()),
                _ => throw new IOException("网络服务的代理字段格式不受支持")
            };
        }
        return result;
    }

    internal static void VerifyFields()
    {
        using var original = new NSMutableDictionary();
        using var bypass = new NSString("ExcludeSimpleHostnames");
        using var flag = NSNumber.FromInt32(1);
        original[bypass] = flag;
        var before = Read(original);
        var intended = Desired(17890);
        using var updated = WithFields(original, intended);
        using var restored = WithFields(updated, before);
        if (!JsonNode.DeepEquals(Read(updated), intended) || !JsonNode.DeepEquals(Read(restored), before) ||
            restored.ObjectForKey(bypass) is not NSNumber unchanged || unchanged.Int32Value != 1)
            throw new IOException("系统代理字段回滚测试失败");
        Console.WriteLine("PASS: native proxy dictionary apply/restore preserved unrelated fields.");
    }

    private static NSMutableDictionary WithFields(NSDictionary original, JsonObject fields)
    {
        var mutable = (NSMutableDictionary)original.MutableCopy();
        foreach (var pair in fields)
        {
            using var key = new NSString(pair.Key);
            if (pair.Value is null) mutable.Remove(key);
            else if (pair.Value.AsValue().TryGetValue<int>(out var number))
            {
                using var value = NSNumber.FromInt32(number);
                mutable[key] = value;
            }
            else
            {
                using var value = new NSString(pair.Value.GetValue<string>());
                mutable[key] = value;
            }
        }
        return mutable;
    }

    private static void Write(Service service, JsonObject fields)
    {
        using var mutable = WithFields(service.Configuration, fields);
        if (SCNetworkProtocolSetConfiguration(service.Proxy, (nint)mutable.Handle) == 0)
            throw new IOException("macOS 拒绝此代理设置");
    }

    private static void Commit(nint prefs)
    {
        if (SCPreferencesCommitChanges(prefs) == 0 || SCPreferencesApplyChanges(prefs) == 0)
            throw new IOException("macOS 未确认代理设置已生效");
    }

    private static void Change(Action<nint, List<Service>> action)
    {
        if (AuthorizationCreate(0, 0, 0, out var authorization) != 0)
            throw new UnauthorizedAccessException("系统授权无法建立");
        using var title = new NSString("HiProx");
        var prefs = SCPreferencesCreateWithAuthorization(0, (nint)title.Handle, 0, authorization);
        try
        {
            if (prefs == 0 || SCPreferencesLock(prefs, 1) == 0) throw new IOException("无法锁定系统网络设置");
            try
            {
                using var type = new NSString("Proxies");
                var network = SCNetworkSetCopyCurrent(prefs);
                if (network == 0) throw new IOException("没有当前网络位置");
                try
                {
                    var collection = SCNetworkSetCopyServices(network);
                    if (collection == 0) throw new IOException("无法获取网络服务");
                    var services = new List<Service>();
                    try
                    {
                        for (nint idx = 0; idx < CFArrayGetCount(collection); idx++)
                        {
                            var service = CFArrayGetValueAtIndex(collection, idx);
                            var enabled = SCNetworkServiceGetEnabled(service) != 0;
                            var id = Runtime.GetNSObject<NSString>((NativeHandle)SCNetworkServiceGetServiceID(service))?.ToString();
                            if (id is null) continue;
                            var proxy = SCNetworkServiceCopyProtocol(service, (nint)type.Handle);
                            if (proxy == 0) continue;
                            var configuration = Runtime.GetNSObject<NSDictionary>((NativeHandle)SCNetworkProtocolGetConfiguration(proxy)) ?? new NSDictionary();
                            services.Add(new Service(id, proxy, configuration, enabled));
                        }
                        action(prefs, services);
                    }
                    finally
                    {
                        foreach (var service in services) CFRelease(service.Proxy);
                        CFRelease(collection);
                    }
                }
                finally { CFRelease(network); }
            }
            finally { SCPreferencesUnlock(prefs); }
        }
        finally
        {
            if (prefs != 0) CFRelease(prefs);
            AuthorizationFree(authorization, 0);
        }
    }

    [DllImport(Security)] private static extern int AuthorizationCreate(nint rights, nint environment, uint flags, out nint authorization);
    [DllImport(Security)] private static extern int AuthorizationFree(nint authorization, uint flags);
    [DllImport(Sc)] private static extern nint SCPreferencesCreateWithAuthorization(nint allocator, nint name, nint id, nint authorization);
    [DllImport(Sc)] private static extern byte SCPreferencesLock(nint prefs, byte wait);
    [DllImport(Sc)] private static extern byte SCPreferencesUnlock(nint prefs);
    [DllImport(Sc)] private static extern byte SCPreferencesCommitChanges(nint prefs);
    [DllImport(Sc)] private static extern byte SCPreferencesApplyChanges(nint prefs);
    [DllImport(Sc)] private static extern nint SCNetworkSetCopyCurrent(nint prefs);
    [DllImport(Sc)] private static extern nint SCNetworkSetCopyServices(nint set);
    [DllImport(Sc)] private static extern byte SCNetworkServiceGetEnabled(nint service);
    [DllImport(Sc)] private static extern nint SCNetworkServiceGetServiceID(nint service);
    [DllImport(Sc)] private static extern nint SCNetworkServiceCopyProtocol(nint service, nint type);
    [DllImport(Sc)] private static extern nint SCNetworkProtocolGetConfiguration(nint protocol);
    [DllImport(Sc)] private static extern byte SCNetworkProtocolSetConfiguration(nint protocol, nint configuration);
    [DllImport(Cf)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(Cf)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(Cf)] private static extern void CFRelease(nint value);
}
