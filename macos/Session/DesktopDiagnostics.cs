using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private bool smartDns;
    private int dnsMinutes = 30;
    private string dnsSuffixes = "cn baidu.com qq.com taobao.com jd.com bilibili.com alipay.com";
    private string[] dnsCandidates = DnsProbe.Defaults.ToArray();
    private string[] dnsPicks = [];
    private DnsReading[] dnsReadings = [];
    private bool dnsVerified;
    private DateTime dnsChecked;
    private string diagnosis = "";
    private bool monitorVisible, monitorPaused, monitorFresh;
    private int monitorEpoch = 1;
    private DateTime monitorAt;
    private JsonArray connectionRows = new();
    private long monitorUp, monitorDown;
    private DateTime rateSampleAt;

    private async Task DiagnosticCommandAsync(string op, JsonElement message)
    {
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或网站检测。"); return; }
        importing = true;
        Publish();
        try
        {
            if (op == "smartDns")
            {
                await SetSmartDnsAsync(message).ConfigureAwait(false);
                return;
            }
            if (op == "networkAudit") { await NetworkAuditAsync().ConfigureAwait(false); return; }
            if (op == "dns")
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                stop.CancelAfter(4000);
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync("claude.ai", stop.Token).ConfigureAwait(false);
                    diagnosis = addresses.Length == 0 ? "无结果" : $"系统解析到 {addresses.Length} 个地址";
                }
                catch (Exception error) when (error is System.Net.Sockets.SocketException or OperationCanceledException)
                { diagnosis = "系统解析失败或超时"; }
                return;
            }
            if (op == "diagnose") await RunHealthAsync(true, lifetime.Token).ConfigureAwait(false);
            if (core is not { } process) { diagnosis = "请先导入可用线路。"; return; }
            var report = new List<string>();
            foreach (var host in DnsProbe.Hosts)
            {
                try
                {
                    var result = await QueryDnsAsync(process, host, null, lifetime.Token).ConfigureAwait(false);
                    report.Add(host + " · " + (DnsAnswered(result) ? "内核 DNS 有应答" : "内核 DNS 未返回地址"));
                }
                catch (HttpRequestException) { report.Add(host + " · 内核查询失败"); }
            }
            diagnosis = string.Join(Environment.NewLine, report);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException)
        { diagnosis = error is InvalidDataException ? error.Message : "诊断未能完成，当前线路设置保持原状。"; }
        finally { importing = false; Publish(); }
    }

    private readonly Dictionary<string, DnsHistory> dnsStats = new();
    private readonly Dictionary<string, string[]> dnsNetworks = new();
    private readonly int[] dnsCoreFailures = new int[3];
    private string dnsNetworkKey = "";
    private bool dnsRunning;

    private bool RouteForeignDns => routingMode != MacRuleEngine.DirectMode;

    private static async Task<DnsReading[]> MeasureResolversAsync(string[][] groups, CoreProcess? current,
        bool routeForeign, CancellationToken token)
    {
        if (routeForeign && current is null)
            throw new InvalidDataException("请先启动可用线路，再验证国外组 DNS。");
        var useCore = current?.TunActive == true;
        using (var slots = new SemaphoreSlim(3))
        {
            var jobs = Enumerable.Range(0, 3).SelectMany(group => groups[group].Select(async server =>
            {
                await slots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var foreignProxy = group == 1 && routeForeign;
                    return useCore || foreignProxy
                        ? await DnsProbe.MeasureThroughCore(group, server, server, current!.Control, token, foreignProxy).ConfigureAwait(false)
                        : await DnsProbe.Measure(group, server, token).ConfigureAwait(false);
                }
                finally { slots.Release(); }
            })).ToArray();
            return await Task.WhenAll(jobs).ConfigureAwait(false);
        }
    }

    private Task? resolverRefresh;
    private async Task RefreshResolversAsync(JsonElement request, string network, string[] original, CancellationToken token)
    {
        try
        {
            var current = core;
            var routeForeign = RouteForeignDns;
            var rows = await MeasureResolversAsync(original.Select(DnsProbe.Servers).ToArray(), current, routeForeign, token)
                .ConfigureAwait(false);
            await commands.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (!smartDns || networkId != network || dnsCandidates != original || core != current ||
                    RouteForeignDns != routeForeign || speedStop != null || siteStop != null)
                { nextDnsCheck = default; return; }
                await SetSmartDnsAsync(request, rows).ConfigureAwait(false);
                Publish();
            }
            finally { commands.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (IsProfileError(e) || e is HttpRequestException or OperationCanceledException)
        { nextDnsCheck = DateTime.UtcNow.AddMinutes(1); Publish("DNS 优选失败，1 分钟后复核。" + e.Message); }
    }

    private async Task SetSmartDnsAsync(JsonElement message, DnsReading[]? measurements = null)
    {
        if (dnsRunning) throw new InvalidDataException("正在优选 DNS，请稍候。");
        var enabled = Bool(message, "enabled");
        var previousNetworks = new Dictionary<string, string[]>(dnsNetworks);
        var before = (smartDns, dnsMinutes, dnsSuffixes, dnsCandidates, dnsPicks, dnsVerified, dnsChecked);
        var applied = false;
        try
        {
            if (!enabled)
            {
                smartDns = false;
                if (core is { } current)
                {
                    await current.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
                    applied = true;
                }
                dnsVerified = false;
                dnsChecked = DateTime.UtcNow;
                SaveProfile(sources, lines, active, pinned);
                diagnosis = "已关闭智能 DNS。";
                return;
            }

            var minutes = Int(message, "minutes");
            var domestic = String(message, "domestic") ?? "";
            if (minutes is < 5 or > 1440 || domestic.Length > 2048 ||
                !message.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() != 3)
                throw new InvalidDataException("请检查 DNS 分组和巡检周期。");
            var suffixes = domestic.Split([',', '，', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
            if (suffixes.Length == 0 || suffixes.Any(value => !ValidSiteHost(value)))
                throw new InvalidDataException("国内域名后缀无效。");
            var groups = candidates.EnumerateArray().Select(value => DnsProbe.Servers(value.GetString() ?? "")).ToArray();

            var key = networkId;
            if (dnsNetworkKey != key) { dnsNetworkKey = key; dnsStats.Clear(); Array.Clear(dnsCoreFailures); }
            var prior = dnsNetworks.GetValueOrDefault(key) ?? (smartDns ? dnsPicks : []);
            var wasEnabled = smartDns;
            if (measurements == null) VaultSnapshotBeforeChange("settings");

            dnsRunning = true;
            diagnosis = "正在验证 DNS 解析与连通性…";
            Publish();
            var measured = measurements ?? await MeasureResolversAsync(groups, core, RouteForeignDns, lifetime.Token)
                .ConfigureAwait(false);
            DnsHistory History(string group, string server)
            {
                var id = group + " " + server;
                if (dnsStats.Count >= 128 && !dnsStats.ContainsKey(id)) dnsStats.Remove(dnsStats.Keys.First());
                if (!dnsStats.TryGetValue(id, out var history)) dnsStats[id] = history = new();
                return history;
            }
            // 历史评分防抖：当前首选异常或仅小幅领先时沿用该网络上次的选择。
            var scored = measured.Select(row => History(row.Group, row.Server).Add(row)).ToArray();
            DnsReading? Alternate(int group, string except) => scored
                .Where(r => r.Group == DnsProbe.Groups[group] && r.Error.Length == 0 && r.Server != except)
                .OrderByDescending(r => r.Score).FirstOrDefault();
            dnsReadings = scored;
            var choices = new string[3];
            var retry = false;
            for (var group = 0; group < choices.Length; group++)
            {
                var previous = group == 1 && RouteForeignDns && !wasEnabled ? "" : prior.ElementAtOrDefault(group) ?? "";
                var current = scored.Where(r => r.Group == DnsProbe.Groups[group]).ToArray();
                var server = DnsHistory.Choose(current, previous, History(DnsProbe.Groups[group], previous).Failures)
                    ?? throw new InvalidDataException(DnsProbe.Groups[group] + "组没有通过验证的 DNS");
                if (current.Any(r => r.Server == server && r.Error.Length > 0)) retry = true;
                choices[group] = server;
            }
            if (retry)
            {
                dnsChecked = DateTime.UtcNow;
                dnsVerified = false;
                nextDnsCheck = DateTime.UtcNow.AddMinutes(1);
                diagnosis = "首选 DNS 异常，已保留原配置，1 分钟后复核。";
                return;
            }

            dnsCandidates = groups.Select(group => string.Join(' ', group)).ToArray();
            dnsPicks = choices;
            dnsMinutes = minutes;
            dnsSuffixes = string.Join(' ', suffixes);
            smartDns = true;
            var same = wasEnabled && before.dnsPicks.SequenceEqual(choices) && before.dnsSuffixes == dnsSuffixes;
            if (core is { } running)
            {
                var scopes = new[] { "direct", "default", "node" };
                for (var attempt = 0; ; attempt++)
                {
                    if (!same || attempt > 0)
                    {
                        await running.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
                        applied = true;
                    }
                    var failed = -1;
                    string? failureDetail = null;
                    for (var i = 0; i < scopes.Length && failed < 0; i++)
                    {
                        try
                        {
                            if (!DnsAnswered(await QueryDnsAsync(running, DnsProbe.Hosts[i], scopes[i], lifetime.Token).ConfigureAwait(false)))
                                failed = i;
                        }
                        catch (HttpRequestException error) when (running.TunActive)
                        {
                            failed = i;
                            failureDetail = error.StatusCode is { } code ? $"（HTTP {(int)code}）" : "";
                        }
                    }
                    if (failed < 0) { Array.Clear(dnsCoreFailures); break; }
                    var failures = ++dnsCoreFailures[failed];
                    var alternate = Alternate(failed, dnsPicks[failed]);
                    // 已启用状态下复核失败未满 3 次视为瞬时异常：保留原配置，1 分钟后重试；否则换备用复核。
                    if ((wasEnabled && failures < 3) || alternate is null || attempt >= 2)
                        throw new InvalidDataException(DnsProbe.Groups[failed] + "组内核 DNS 复核未通过" + failureDetail + "，已恢复原解析设置，1 分钟后重试。");
                    dnsPicks[failed] = alternate.Server;
                }
            }
            if (key.Length > 0)
            {
                if (dnsNetworks.Count >= 32 && !dnsNetworks.ContainsKey(key)) dnsNetworks.Remove(dnsNetworks.Keys.First());
                dnsNetworks[key] = (string[])dnsPicks.Clone();
            }
            if (applied && Connected && core != null && !await RoutesReadyAsync(core, lifetime.Token))
                throw new InvalidDataException("DNS 调整后线路验证未通过，已恢复原解析设置。");
            dnsVerified = core != null;
            dnsChecked = DateTime.UtcNow;
            nextDnsCheck = DateTime.UtcNow.AddMinutes(minutes);
            SaveProfile(sources, lines, active, pinned);
            diagnosis = dnsVerified ? "智能 DNS 已启用，三组复核通过。" : "智能 DNS 设置已保存，待内核启动后生效。";
        }
        catch
        {
            (smartDns, dnsMinutes, dnsSuffixes, dnsCandidates, dnsPicks, dnsVerified, dnsChecked) = before;
            dnsNetworks.Clear();
            foreach (var pair in previousNetworks) dnsNetworks[pair.Key] = pair.Value;
            nextDnsCheck = DateTime.UtcNow.AddMinutes(1);
            if (applied && core is not null)
                await core.ReconfigureAsync(CoreSettings(), routePaused ? "REJECT" : active, lifetime.Token).ConfigureAwait(false);
            throw;
        }
        finally { dnsRunning = false; }
    }

    private async Task VerifyNetworkPathAsync(CoreProcess current, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        if (current.TunActive || smartDns || StrategyDns("NodeDns").Length > 0)
        {
            JsonObject answer;
            try
            {
                var trace = current.TunDiagnostic;
                trace?.Record("node-dns-start", current.ProcessId, DnsProbe.Hosts[2]);
                answer = await QueryDnsAsync(current, DnsProbe.Hosts[2], "node", timeout.Token, trace).ConfigureAwait(false);
            }
            catch (HttpRequestException error)
            {
                var status = error.StatusCode is { } code ? $"（HTTP {(int)code}）" : "";
                throw new IOException($"节点 DNS 实时查询失败{status}。", error);
            }
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            {
                throw new IOException("等待节点 DNS 实时查询超时。", error);
            }
            if (!DnsAnswered(answer)) throw new IOException("节点 DNS 实时复核失败：未收到可用的 IPv4 地址。");
        }
        if (!current.TunActive) return;
        var tunTrace = current.TunDiagnostic;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false });
        var fallback = AlternateTarget();
        var targets = fallback is null ? new[] { MeasurementTarget } : new[] { MeasurementTarget, fallback };
        foreach (var url in targets)
        {
            using var probe = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            probe.CancelAfter(TimeSpan.FromSeconds(StrategyNumber("MainTimeoutSeconds")));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, probe.Token).ConfigureAwait(false);
                tunTrace?.Record("tun-connectivity-response", current.ProcessId,
                    $"host={url.IdnHost} http={(int)result.StatusCode}");
                if (result.StatusCode == HttpStatusCode.NoContent) return;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                tunTrace?.Record("tun-connectivity-error", current.ProcessId, url.IdnHost, error);
                token.ThrowIfCancellationRequested();
            }
        }
        throw new IOException("TUN 应用连通性复核失败，请检查 DNS 与路由。");
    }

    private static IPAddress[] Answers(JsonObject result) =>
        result["Answer"] is JsonArray rows ? rows.Where(row => row?["type"]?.ToString() == "1")
            .Select(row => IPAddress.TryParse(row?["data"]?.ToString(), out var ip) ? ip : null).OfType<IPAddress>().ToArray() : [];
    private static bool DnsAnswered(JsonObject result) => Answers(result).Any(DnsProbe.Public);

    private static async Task<JsonObject> QueryDnsAsync(CoreProcess process, string host, string? group, CancellationToken token,
        TunDiagnostic? trace = null)
    {
        var path = "dns/query?type=A&name=" + Uri.EscapeDataString(host);
        if (group is not null) path += "&hiprox-resolver=" + Uri.EscapeDataString(group) + "&fresh=1";
        if (trace is not null) path += "&hiprox-tun-trace=" + trace.Id;
        using var response = await process.Control.GetAsync(path, token).ConfigureAwait(false);
        if (trace is not null)
        {
            trace.Record("node-dns-response", process.ProcessId, $"http={(int)response.StatusCode}");
            if (!response.IsSuccessStatusCode)
            {
                try
                {
                    trace.Record("node-dns-core-error", process.ProcessId,
                        await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
                catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
                { trace.Record("node-dns-error-body-unavailable", process.ProcessId, error: error); }
            }
        }
        response.EnsureSuccessStatusCode();
        var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))!.AsObject();
        if (group != null && (data["resolver"]?.ToString() != group || data["fresh"]?.GetValue<bool>() != true))
            return new JsonObject();
        return data;
    }

    private void ConfigureSmartDns(JsonObject dns)
    {
        if (!smartDns || dnsPicks.Length != 3) return;
        var applied = dnsPicks.Select(DnsProbe.Format).ToArray();
        var policy = new JsonObject();
        foreach (var suffix in dnsSuffixes.Split(' ', StringSplitOptions.RemoveEmptyEntries)) policy["+." + suffix] = applied[0];
        foreach (var suffix in new[] { "lan", "local", "localhost", "home.arpa", "in-addr.arpa", "ip6.arpa" }) policy["+." + suffix] = "system";
        dns["enhanced-mode"] ??= "redir-host";
        dns["cache-algorithm"] = "arc";
        // Use the same Core selector as the foreign-probe query. The node resolver remains separate.
        dns["nameserver"] = JsonNodes.FromStrings([RouteForeignDns ? applied[1] + "#" + CoreProcess.MainGroup : applied[1]]);
        dns["nameserver-policy"] = policy;
        dns["direct-nameserver"] = JsonNodes.FromStrings([applied[0]]);
        dns["direct-nameserver-follow-policy"] = true;
        dns["proxy-server-nameserver"] = JsonNodes.FromStrings([applied[2]]);
    }

    private JsonObject DnsState()
    {
        var readings = new JsonArray();
        foreach (var row in dnsReadings)
            readings.Add((JsonNode)new JsonObject
            {
                ["Group"] = row.Group,
                ["Server"] = row.Server,
                ["Ms"] = row.Ms,
                ["Connect"] = row.Connect,
                ["Error"] = row.Error,
                ["Rate"] = row.Rate,
                ["Failures"] = row.Failures,
                ["Score"] = row.Score,
                ["Jitter"] = row.Jitter
            });
        return new JsonObject
        {
            ["plan"] = new JsonObject
            {
                ["Enabled"] = smartDns,
                ["Minutes"] = dnsMinutes,
                ["Domestic"] = dnsSuffixes,
                ["Candidates"] = JsonNodes.FromStrings(dnsCandidates),
                ["Picks"] = JsonNodes.FromStrings(dnsPicks)
            },
            ["rows"] = readings,
            ["running"] = dnsRunning,
            ["effective"] = smartDns && core != null ? JsonNodes.FromStrings(dnsPicks.Select(DnsProbe.Format)) : new JsonArray(),
            ["applied"] = smartDns && core is not null,
            ["verified"] = dnsVerified,
            ["status"] = diagnosis,
            ["time"] = dnsChecked == default ? "" : dnsChecked.ToLocalTime().ToString("HH:mm:ss")
        };
    }

    private async Task MonitorCommandAsync(string op, JsonElement message)
    {
        if (op == "monitorStats")
        {
            var days = Int(message, "days");
            if (days is not (1 or 7 or 30)) return;
            statsDays = days;
            statsKey = String(message, "key") ?? "";
            statsRequest = Int(message, "request");
            Publish();
            return;
        }
        if (op == "monitorView")
        {
            monitorVisible = Bool(message, "active");
            if (!monitorVisible)
            {
                monitorEpoch++;
                monitorFresh = false;
                connectionRows = new();
                monitorAt = default;
            }
        }
        if (op == "monitorPause")
        {
            var paused = Bool(message, "paused");
            if (monitorPaused != paused)
            {
                monitorPaused = paused;
                monitorEpoch++;
                monitorFresh = false;
                if (!monitorPaused) { connectionRows = new(); monitorAt = rateSampleAt = default; processError = ""; }
            }
        }
        if (op == "monitorRule")
        {
            var type = String(message, "type");
            var action = String(message, "action") ?? "";
            if (!MonitorCurrent(Int(message, "epoch"))) { Publish("连接快照已过期，请刷新后重试。"); return; }
            var row = connectionRows.FirstOrDefault(item => item?["id"]?.GetValue<string>() == String(message, "id"));
            if (row is null) { Publish("该连接已结束或已刷新。"); return; }
            if (type is not ("DOMAIN" or "DOMAIN-SUFFIX" or "PROCESS-NAME")) { Publish("请选择域名规则类型。"); return; }
            var value = row[type == "PROCESS-NAME" ? "process" : "host"]?.ToString() ?? "";
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            if (userRules.Any(rule => rule.Type == type && string.Equals(rule.Value, value, comparison)))
            { Publish("已有同目标规则，请在自定义规则页编辑。"); return; }
            var rules = MacRuleEngine.Write(userRules);
            rules.Insert(0, new JsonObject { ["Type"] = type, ["Value"] = value, ["Action"] = action, ["Enabled"] = true });
            using var doc = JsonDocument.Parse(new JsonObject { ["rules"] = rules }.ToJsonString());
            await RuleCommandAsync("saveRules", doc.RootElement).ConfigureAwait(false);
            return;
        }
        if (op == "monitorClose")
        {
            var id = String(message, "id") ?? "";
            if (!monitorFresh || !Bool(message, "confirmed") || !MonitorCurrent(Int(message, "epoch")) ||
                !connectionRows.Any(row => row?["id"]?.GetValue<string>() == id) || core is not { } current)
            { Publish("连接快照已过期，请刷新后重试。"); return; }
            try
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                stop.CancelAfter(TimeSpan.FromSeconds(4));
                using var reply = await current.Control.DeleteAsync("connections/" + Uri.EscapeDataString(id), stop.Token).ConfigureAwait(false);
                if (reply.StatusCode != HttpStatusCode.NotFound) reply.EnsureSuccessStatusCode();
                monitorFresh = false;
                monitorEpoch++;
            }
            catch (HttpRequestException) { Publish("内核未确认连接已关闭。"); return; }
        }
        await RefreshMonitorAsync(lifetime.Token).ConfigureAwait(false);
        Publish();
    }

    private long monitorStamp;
    private int connectionCount;
    private string monitorError = "";
    private bool MonitorCurrent(int epoch) => monitorFresh && monitorVisible && !monitorPaused && !windowHidden &&
        core is { Dead: false } && core == monitorCore && epoch == monitorEpoch &&
        Stopwatch.GetElapsedTime(monitorStamp) <= TimeSpan.FromSeconds(5);

    private CoreProcess? monitorCore;
    private bool processDetails;
    private DateTime retryProcessDetails;
    private string processError = "";

    internal JsonArray MonitorRows(JsonArray snapshot)
    {
        var next = new JsonArray();
        var previous = connectionRows.OfType<JsonObject>().ToDictionary(item => item["id"]!.ToString());
        var seconds = Stopwatch.GetElapsedTime(monitorStamp).TotalSeconds;
        var seenIds = new HashSet<string>();

        foreach (var row in snapshot)
        {
            if (row is not JsonObject item || item["id"] is null || item["metadata"] is not JsonObject info) continue;
            if (!Guid.TryParseExact(item["id"]!.ToString(), "D", out _) || !seenIds.Add(item["id"]!.ToString())) continue;
            previous.TryGetValue(item["id"]!.ToString(), out var before);
            if (!JsonNode.DeepEquals(before?["start"], item["start"])) before = null;
            long? RateOf(string field, string key)
            {
                if (seconds <= 0 || seconds > 90 || before?[key] is not { } old || item[field] is not { } value) return null;
                long difference = value.GetValue<long>() - old.GetValue<long>();
                return difference >= 0 ? (long)(difference / seconds) : null;
            }
            var chain = string.Join(" → ", (item["chains"]?.AsArray() ?? new JsonArray()).Select(part => LineOf(part?.ToString() ?? "")?.Name ?? part?.ToString() ?? ""));
            next.Add((JsonNode)new JsonObject
            {
                ["id"] = item["id"]!.DeepClone(),
                ["host"] = info["host"]?.ToString() ?? "",
                ["ip"] = info["destinationIP"]?.ToString(),
                ["port"] = info["destinationPort"]?.ToString(),
                ["network"] = info["network"]?.ToString() ?? "",
                ["inbound"] = info["type"]?.ToString(),
                ["process"] = info["process"]?.ToString(),
                ["path"] = info["processPath"]?.ToString(),
                ["line"] = chain,
                ["chain"] = chain,
                ["rule"] = item["rule"]?.ToString(),
                ["rulePayload"] = item["rulePayload"]?.ToString(),
                ["up"] = item["upload"]?.DeepClone() ?? JsonValue.Create(0),
                ["down"] = item["download"]?.DeepClone() ?? JsonValue.Create(0),
                ["upRate"] = RateOf("upload", "up"),
                ["downRate"] = RateOf("download", "down"),
                ["start"] = item["start"]?.DeepClone()
            });
        }
        return next;
    }

    private async Task RefreshMonitorAsync(CancellationToken token)
    {
        if (core is not { } current) { monitorFresh = false; return; }
        if (monitorCore != current)
        {
            monitorCore = current;
            monitorEpoch++;
            monitorFresh = processDetails = false;
            connectionRows = new();
            monitorAt = retryProcessDetails = rateSampleAt = default;
            monitorUp = monitorDown = controlFailures = 0;
            processError = "";
        }
        var details = !windowHidden && monitorVisible && !monitorPaused;
        if (details != processDetails && DateTime.UtcNow >= retryProcessDetails)
        {
            try
            {
                using var body = new StringContent(new JsonObject { ["find-process-mode"] = details ? "always" : "strict" }.ToJsonString(),
                    System.Text.Encoding.UTF8, "application/json");
                using var patch = await current.Control.PatchAsync("configs", body, token).ConfigureAwait(false);
                patch.EnsureSuccessStatusCode();
                processDetails = details;
                processError = "";
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
            {
                processError = "进程查询模式切换失败。";
                retryProcessDetails = DateTime.UtcNow.AddSeconds(20);
            }
        }
        if (!details && !Connected) { controlFailures = 0; monitorFresh = false; return; }
        try
        {
            using var response = await current.Control.GetAsync(details ? "connections" : "connections?summary=1", token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var data = JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false))!.AsObject();
            controlFailures = 0;
            var snapshot = data["connections"]?.AsArray();
            connectionCount = data["count"]?.GetValue<int>() ?? snapshot?.Count ?? 0;
            var next = details && snapshot != null ? MonitorRows(snapshot) : new JsonArray();
            lock (sync)
            {
                var instant = DateTime.UtcNow;
                var elapsed = (instant - rateSampleAt).TotalSeconds;
                rateSampleAt = instant;
                monitorError = "";
                if (details) { connectionRows = next; monitorAt = instant; monitorStamp = Stopwatch.GetTimestamp(); }
                var previousUp = monitorUp;
                var previousDown = monitorDown;
                monitorUp = data["uploadTotal"]?.GetValue<long>() ?? 0;
                monitorDown = data["downloadTotal"]?.GetValue<long>() ?? 0;
                if (elapsed > 0 && elapsed < 90)
                {
                    rateDown = Math.Max(0, monitorDown - previousDown) / elapsed;
                    rateUp = Math.Max(0, monitorUp - previousUp) / elapsed;
                    if (rateDown + rateUp >= 512 * 1024) quietUntil = instant.AddSeconds(8);
                }
                var local = instant.ToLocalTime();
                var stamp = new DateTimeOffset(local.Date.AddHours(local.Hour / 3 * 3)).ToUnixTimeSeconds();
                var last = trafficHistory.GetValueOrDefault(stamp);
                trafficHistory[stamp] = (last.Down + Math.Max(0, monitorDown - previousDown),
                    last.Up + Math.Max(0, monitorUp - previousUp));
                foreach (var expired in trafficHistory.Keys.Where(hour => hour < stamp - 31 * 86400).ToArray())
                    trafficHistory.Remove(expired);
                monitorFresh = details;
                if (details) monitorEpoch++;
            }
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !token.IsCancellationRequested)
        {
            controlFailures++;
            monitorError = monitorAt == default ? "无法读取内核连接快照" : "无法读取内核连接快照，显示上次快照";
            monitorFresh = false;
        }
    }

    private int statsDays = 1, statsRequest;
    private string statsKey = "";
    private readonly Dictionary<long, (long Down, long Up)> trafficHistory = new();

    private JsonArray TrafficHistory()
    {
        var rows = new JsonArray();
        foreach (var (hour, traffic) in trafficHistory)
            rows.Add((JsonNode)new JsonArray(JsonValue.Create(hour), JsonValue.Create(traffic.Down), JsonValue.Create(traffic.Up)));
        return rows;
    }

    private JsonObject MonitorState() => new()
    {
        ["available"] = core is { Dead: false },
        ["processWarning"] = processError,
        ["error"] = monitorError,
        ["fresh"] = MonitorCurrent(monitorEpoch),
        ["paused"] = monitorPaused,
        ["epoch"] = monitorEpoch,
        ["asOf"] = monitorAt == default ? null : JsonValue.Create(monitorAt),
        ["rows"] = monitorVisible ? connectionRows.DeepClone() : new JsonArray(),
        ["upTotal"] = monitorUp,
        ["downTotal"] = monitorDown,
        ["traffic"] = TrafficHistory(),
        ["stats"] = monitorVisible ? MonitorStats() : null
    };

    private JsonObject SaveDiagnostics() => new()
    {
        ["networks"] = new JsonObject(dnsNetworks.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonNodes.FromStrings(p.Value)))),
        ["smartDns"] = smartDns,
        ["minutes"] = dnsMinutes,
        ["domestic"] = dnsSuffixes,
        ["candidates"] = JsonNodes.FromStrings(dnsCandidates),
        ["picks"] = JsonNodes.FromStrings(dnsPicks),
        ["sites"] = JsonNodes.FromStrings(siteHosts),
        ["pins"] = JsonNodes.FromStrings(sitePins),
        ["siteInterval"] = siteInterval,
        ["siteTimeout"] = siteTimeout
    };

    private void RestoreDiagnostics(JsonObject profile)
    {
        if (profile["diagnostics"] is not JsonObject saved) return;
        dnsNetworks.Clear();
        if (saved["networks"] is JsonObject networks)
            foreach (var pair in networks.Take(32))
                if (Strings(pair.Value) is { Length: 3 } picks) dnsNetworks[pair.Key] = picks;
        smartDns = saved["smartDns"]?.GetValue<bool>() ?? false;
        dnsMinutes = saved["minutes"]?.GetValue<int>() ?? 30;
        dnsSuffixes = saved["domestic"]?.GetValue<string>() ?? dnsSuffixes;
        dnsCandidates = Strings(saved["candidates"]);
        dnsPicks = Strings(saved["picks"]);
        siteHosts = Strings(saved["sites"]);
        sitePins = Strings(saved["pins"]);
        siteInterval = saved["siteInterval"]?.GetValue<int>() ?? 30;
        siteTimeout = saved["siteTimeout"]?.GetValue<int>() ?? 6;
    }

    private static string[] Strings(JsonNode? array) => array?.AsArray().Select(value => value!.GetValue<string>()).ToArray() ?? [];
}
