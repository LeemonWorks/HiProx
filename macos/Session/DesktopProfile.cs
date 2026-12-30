using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private bool profileRestored;
    private bool profileBlocked;
    private bool profileKeychainBlocked, proxyKeychainBlocked;

    internal Func<bool>? CanRetryProfileKeychain { get; init; }
    internal Action? RetryProfileKeychain { get; init; }

    private bool UsesProtectedProfile(string? op, JsonElement message) => op switch
    {
        "commitImport" => pending is { } stage && stage.Expires > DateTime.UtcNow && stage.Token == String(message, "token"),
        "previewImport" => message.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() is >= 1 and <= 32,
        "tun" => Bool(message, "enable") && profileKeychainBlocked,
        "power" or "repairNetwork" or "update" or "updateOne" or
        "saveSubscriptionRequest" or "settings" or "desktop" or "compact" or "strategySave" or
        "localPortSave" or "routing" or "filters" or "global" or "saveRules" or "remoteRules" or
        "smartDns" or "monitor" or "mainPeriod" or "clearHistory" or "speedBudget" or "siteSettings" => true,
        _ => false
    };

    private async Task EnsureProfileKeychainAsync()
    {
        if (CanRetryProfileKeychain?.Invoke() != true || RetryProfileKeychain is null) return;
        if (importing || speedStop is not null || siteStop is not null)
            throw new IOException("请先结束当前操作，再继续需要钥匙串的操作。");

        RetryProfileKeychain();
        if (profileKeychainBlocked || proxyKeychainBlocked)
            await RestoreProfileAsync(retryKeychain: true).ConfigureAwait(false);
        if (profileBlocked) throw new IOException("本机配置仍无法读取，已保留原配置。");
        if (autoBudgetBlocked)
        {
            autoBudgetBlocked = false;
            LoadAutoBudget();
        }
        if (qualityBlocked)
        {
            qualityBlocked = false;
            qualityError = "";
            LoadQuality();
        }
    }

    private void ReportProfileKeychainError(string? op, JsonElement message, string error)
    {
        if (op is "previewImport" or "commitImport" or "saveSubscriptionRequest")
            IntakeError(message, error);
        else if (op == "strategySave")
            Send(new JsonObject { ["kind"] = "strategyReply", ["request"] = Int(message, "request"), ["error"] = error });
        else if (op == "localPortSave")
            Send(new JsonObject
            {
                ["kind"] = "localPortReply", ["request"] = Int(message, "request"), ["error"] = error,
                ["configured"] = StrategyNumber("Port"), ["port"] = JsonNodes.Value(core?.ProxyPort)
            });
        else Publish(error);
    }

    private async Task RestoreProfileAsync(bool retryKeychain = false)
    {
        if (profileStore is null || profileRestored && !retryKeychain)
        {
            Publish();
            return;
        }
        profileRestored = true;
        string? notice = null;
        try
        {
            if (systemProxy is not null && (!retryKeychain || proxyKeychainBlocked))
            {
                try
                {
                    await systemProxy.RestoreAsync().ConfigureAwait(false);
                    proxyKeychainBlocked = proxyRestorePending = false;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    proxyKeychainBlocked = error is ProfileKeychainException;
                    proxyRestorePending = true;
                    notice = "上次系统代理未能自动恢复。请在诊断页修复连接。";
                }
            }
            if (retryKeychain && !profileKeychainBlocked) return;
            profileKeychainBlocked = profileBlocked = false;
            if (profileStore.Load() is not { } saved) return;
            if (saved["version"]?.GetValue<int>() != 1) throw new InvalidDataException("未知配置版本");
            RestoreExits(saved["exits"] as JsonObject);
            RestorePreferences(saved);
            RestoreRules(saved);
            RestoreRouting(saved);
            RestoreDiagnostics(saved);
            var restoredSources = saved["sources"]!.AsArray().Select(ReadSource).ToArray();
            var restoredLines = saved["lines"]!.AsArray().Select(ReadLine).ToArray();
            var sourceKeys = restoredSources.Select(source => source.Key).ToHashSet();
            if (sourceKeys.Count != restoredSources.Length || restoredLines.Any(line => !sourceKeys.Contains(line.SourceKey)) ||
                restoredLines.Select(line => line.Id).Distinct().Count() != restoredLines.Length)
                throw new InvalidDataException("配置中的来源和线路不一致");
            MigrateExitKeys(restoredLines);
            RestoreTraffic(saved, restoredLines, restoredSources);
            var restoredActive = saved["active"]?.GetValue<string>();
            var restoredPinned = saved["pinned"]?.GetValue<string>();
            if (!restoredLines.Any(line => line.Id == restoredActive)) restoredActive = restoredLines.FirstOrDefault()?.Id;
            if (!restoredLines.Any(line => line.Id == restoredPinned)) restoredPinned = null;
            RestoreSpeed(saved["speed"], restoredLines);
            layout = saved["layout"]?.GetValue<string>() ?? layout;
            homeLayout = saved["home"]?.GetValue<string>() ?? homeLayout;
            theme = saved["theme"]?.GetValue<string>() ?? theme;
            language = saved["language"]?.GetValue<string>() ?? language;
            autoRefresh = saved["autoRefresh"]?.GetValue<bool>() ?? true;
            foreach (var id in saved["favorites"]!.AsArray().Select(value => value!.GetValue<string>()))
                if (restoredLines.Any(line => line.Id == id)) favorites.Add(id);
            lineNumber = restoredLines.Select(line => int.TryParse(line.Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0)
                .DefaultIfEmpty().Max();
            sources = restoredSources;
            lines = restoredLines;
            active = restoredActive;
            pinned = restoredPinned;
            if (!SafeStart && active is not null && !await StartCachedCoreAsync(DateTime.UtcNow, lifetime.Token).ConfigureAwait(false))
                notice = "配置已加载，内核暂时无法启动。请检查端口或内核文件，稍后将自动重试。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or System.ComponentModel.Win32Exception or
            NullReferenceException or FormatException)
        {
            profileBlocked = true;
            profileKeychainBlocked = error is ProfileKeychainException;
            notice = profileKeychainBlocked ? "HiProx 需要钥匙串密钥才能解密已有订阅和配置。原数据已保留，执行相关操作时可重新授权。"
                : "无法恢复本机配置，原配置已保留。请检查钥匙串或重新打开应用。";
        }
        finally
        {
            Publish(notice);
        }
    }

    private DateTime nextCachedStart;

    internal async Task<bool> StartCachedCoreAsync(DateTime now, CancellationToken token)
    {
        if (core is not null || active is null || profileBlocked || now < nextCachedStart) return false;
        nextCachedStart = now.AddMinutes(1);
        CoreProcess? candidate = null;
        try
        {
            candidate = await CoreProcess.StartAsync(executable, lines.Select(line => line.Config).ToArray(),
                token, CoreSettings()).ConfigureAwait(false);
            active = await WarmAsync(candidate, lines, excluded, active, true, false, token).ConfigureAwait(false);
            await candidate.SelectLineAsync(routePaused ? "REJECT" : active, token).ConfigureAwait(false);
            RecoveryUntil = DateTime.UtcNow.AddSeconds(15);
            core = candidate;
            candidate = null;
            return true;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OperationCanceledException && !token.IsCancellationRequested)
        { return false; }
        finally { if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false); }
    }

    private void SaveProfile(Source[] nextSources, Line[] nextLines, string? nextActive, string? nextPinned)
    {
        if (profileStore is null) return;
        if (profileBlocked) throw new IOException("当前配置无法读取，已停止覆盖保存");
        var savedSources = new JsonArray();
        foreach (var source in nextSources)
            savedSources.Add((JsonNode)new JsonObject
            {
                ["key"] = source.Key, ["name"] = source.Name, ["url"] = source.Url, ["remark"] = source.Remark,
                ["originalBody"] = source.OriginalBody, ["automaticTitle"] = source.AutomaticTitle, ["integrity"] = source.Integrity?.DeepClone(),
                ["hours"] = source.Hours, ["options"] = OptionsJson(source.Options), ["agent"] = source.Agent, ["usage"] = source.Usage,
                ["percent"] = source.Percent, ["expires"] = source.Expiry?.ToUnixTimeSeconds(), ["updated"] = JsonNodes.Value(source.Updated)
            });
        var savedLines = new JsonArray();
        foreach (var line in nextLines)
            savedLines.Add((JsonNode)new JsonObject
            {
                ["id"] = line.Id, ["name"] = line.Name, ["type"] = line.Type, ["source"] = line.SourceKey,
                ["alias"] = line.Alias, ["config"] = JsonNodes.FromMap(line.Config)
            });
        var ids = nextLines.Select(line => line.Id).ToHashSet();
        profileStore.Save(new JsonObject
        {
            ["version"] = 1, ["sources"] = savedSources, ["lines"] = savedLines,
            ["active"] = nextActive, ["pinned"] = nextPinned, ["layout"] = layout,
            ["home"] = homeLayout, ["theme"] = theme, ["language"] = language,
            ["autoRefresh"] = autoRefresh, ["preferences"] = SavePreferences(),
            ["exits"] = SaveExits(),
            ["traffic"] = SaveTraffic(),
            ["routing"] = SaveRouting(nextLines),
            ["rules"] = SaveRules(),
            ["diagnostics"] = SaveDiagnostics(),
            ["favorites"] = JsonNodes.FromStrings(favorites.Where(ids.Contains)),
            ["speed"] = SaveSpeed(nextLines)
        });
    }

    private void SaveAndPublish(string? notice = null, Action? rollback = null)
    {
        lock (sync)
        {
            try { SaveProfile(sources, lines, active, pinned); }
            catch (Exception error) when (IsProfileError(error)) {
                rollback?.Invoke();
                notice = "本机配置未保存，已有配置文件保持原状。";
            }
            Publish(notice);
        }
    }

    private static Source ReadSource(JsonNode? value)
    {
        var source = value!.AsObject();
        var options = source["options"]!.AsObject();
        var headers = options["Headers"]!.AsObject().ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>());
        return new Source(source["key"]!.GetValue<string>(), source["name"]!.GetValue<string>(), source["url"]!.GetValue<string>(),
            source["remark"]!.GetValue<string>(), RemoteSubscriptions.Validate(new RemoteSubscriptionOptions(
            options["Mode"]!.GetValue<string>(), options["UserAgent"]!.GetValue<string>(), headers, options["CrossOrigin"]!.GetValue<bool>())),
            source["agent"]!.GetValue<string>(), source["usage"]!.GetValue<string>(), source["percent"]?.GetValue<double>(),
            source["expires"] is { } expiry ? DateTimeOffset.FromUnixTimeSeconds(expiry.GetValue<long>()) : null,
            source["updated"]?.GetValue<DateTime>(), Math.Clamp(source["hours"]?.GetValue<int>() ?? 24, 0, 720),
            source["automaticTitle"]?.GetValue<string>() ?? "", source["integrity"]?.DeepClone() as JsonObject, source["originalBody"]?.GetValue<string>());
    }

    private static Line ReadLine(JsonNode? value)
    {
        var line = value!.AsObject();
        var id = line["id"]!.GetValue<string>();
        if (id.Length < 2 || id[0] != 'M' || !int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
            throw new InvalidDataException("线路标识无效");
        var config = (Dictionary<string, object>)ReadConfigValue(line["config"])!;
        config["name"] = id;
        return new Line(id, line["name"]!.GetValue<string>(), line["type"]!.GetValue<string>(), config, line["source"]!.GetValue<string>(), line["alias"]?.GetValue<string>() ?? "");
    }

    private static object? ReadConfigValue(JsonNode? node) => node switch
    {
        null => null,
        JsonObject values => values.ToDictionary(pair => pair.Key, pair => ReadConfigValue(pair.Value)!),
        JsonArray values => values.Select(ReadConfigValue).ToList(),
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value when value.TryGetValue<bool>(out var flag) => flag,
        JsonValue value when value.TryGetValue<int>(out var number) => number,
        JsonValue value when value.TryGetValue<long>(out var wide) => wide,
        JsonValue value when value.TryGetValue<double>(out var real) => real,
        _ => throw new InvalidDataException("配置值类型无效")
    };

    private static bool IsProfileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidOperationException or InvalidDataException;
}
