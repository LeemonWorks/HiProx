using System.Text.Json;
using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private sealed record Source(string Key, string Name, string Url, string Remark,
        RemoteSubscriptionOptions Options, string Agent = "", string Usage = "",
        double? Percent = null, DateTimeOffset? Expiry = null, DateTime? Updated = null, int Hours = 24);
    private sealed record Pending(string Token, Source[] Sources, Line[] Lines, bool Protected);
    private Source[] sources = [];
    private readonly Dictionary<string, string> sourceErrors = new(StringComparer.Ordinal);
    private Pending? pending;
    private (int Request, string Key)? removal;
    private int removalSequence;
    private int lineNumber;

    private async Task PreviewAsync(JsonElement message)
    {
        pending = null;
        if (speedStop is not null || siteStop is not null) { IntakeError(message, "请先结束测速或站点检测。"); return; }
        if (!message.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            IntakeError(message, "请选择文件或粘贴节点配置。");
            return;
        }
        if (String(message, "id") is { Length: > 0 } edit)
        {
            PreviewNodeEdit(message, items, edit);
            return;
        }
        var nextSources = sources.ToList();
        var nextLines = lines.ToList();
        var preview = new List<Line>();
        var errors = new List<string>();
        var remark = (String(message, "remark") ?? "").Trim();
        if (remark.Length > 40 || remark.Any(char.IsControl)) { IntakeError(message, "来源备注无效。"); return; }
        var replaced = 0;
        var protectedDrop = false;
        importing = true;
        Publish();
        try
        {
            var options = ReadOptions(message);
            foreach (var item in items.EnumerateArray().Take(32))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var input = String(item, "text") ?? "";
                var remote = Bool(item, "remote");
                var existing = remote ? nextSources.FindIndex(source => source.Url == input) : -1;
                var before = existing < 0 ? null : nextSources[existing];
                var name = Path.GetFileName(String(item, "name") ?? "");
                var source = before ?? new Source(Guid.NewGuid().ToString("N"), name.Length == 0 ? "本地导入" : name, remote ? input : "", remark, options);
                try
                {
                    if (remote)
                        (source, input) = await FetchSourceAsync(source with { Options = options }).ConfigureAwait(false);
                    var old = nextLines.Where(line => line.SourceKey == source.Key).ToArray();
                    var next = ParseSource(source, input, old, errors);
                    if (next.Length == 0) continue;
                    if (existing >= 0)
                    {
                        replaced++;
                        protectedDrop |= NeedsConfirmation(old, next);
                        nextSources[existing] = source;
                    }
                    else nextSources.Add(source);
                    nextLines.RemoveAll(line => line.SourceKey == source.Key);
                    nextLines.AddRange(next);
                    preview.AddRange(next);
                }
                catch (InvalidDataException error) { errors.Add(error.Message); }
            }
            if (preview.Count != 0)
                pending = new Pending(Guid.NewGuid().ToString("N"), nextSources.ToArray(), nextLines.ToArray(), protectedDrop);
            var rows = new JsonArray();
            var rejected = ExcludedNodes(nextLines.ToArray(), nextSources.ToArray());
            var seen = nextLines.Except(preview).Select(line => line.Identity).ToHashSet();
            foreach (var line in preview)
                rows.Add((JsonNode)new JsonObject
                {
                    ["id"] = line.Id, ["name"] = line.Name, ["type"] = line.Type, ["origin"] = nextSources.First(source => source.Key == line.SourceKey).Name,
                    ["region"] = line.Region, ["duplicate"] = !seen.Add(line.Identity), ["filtered"] = rejected.Contains(line.Id)
                });
            Intake(message, new JsonObject
            {
                ["token"] = pending?.Token, ["rows"] = rows, ["errors"] = JsonNodes.FromStrings(errors),
                ["replace"] = replaced, ["protectedDrop"] = protectedDrop
            });
        }
        catch (InvalidDataException error) { IntakeError(message, error.Message); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { importing = false; Publish(); }
    }

    private async Task<(Source Source, string Body)> FetchSourceAsync(Source source)
    {
        var result = await RemoteSubscriptions.FetchAsync(source.Url, source.Options, core?.ProxyPort ?? 0,
            source.Agent, lifetime.Token, subscriptionTransport).ConfigureAwait(false);
        return (source with { Name = result.Name, Agent = result.Agent, Usage = result.Usage,
            Percent = result.RemainingPercent, Expiry = result.Expires, Updated = result.Updated }, result.Body);
    }

    private Line[] ParseSource(Source source, string body, Line[] previous, List<string> errors)
    {
        var parsed = SubscriptionImport.Parse(body);
        errors.AddRange(parsed.Errors);
        var next = parsed.Lines.Select(definition =>
        {
            var name = definition["name"].ToString()!;
            var type = definition["type"].ToString()!;
            var config = new Dictionary<string, object>(definition);
            if (type == "hysteria2") config.TryAdd("handshake-timeout", 10);
            return new Line("", name, type, config, source.Key);
        }).ToArray();
        var before = previous.ToLookup(line => line.Identity);
        var after = next.ToLookup(line => line.Identity);
        var priorNames = previous.ToLookup(line => line.Name);
        var nextNames = next.ToLookup(line => line.Name);
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < next.Length; index++)
        {
            var line = next[index];
            var original = before[line.Identity].FirstOrDefault(item => item.Name == line.Name && !used.Contains(item.Id));
            if (original is null && before[line.Identity].Count() == 1 && after[line.Identity].Count() == 1)
            {
                var single = before[line.Identity].First();
                if (priorNames[single.Name].Count() == 1 && nextNames[line.Name].Count() == 1) original = single;
            }
            var id = original?.Id ?? $"M{++lineNumber}";
            used.Add(id);
            line.Config["name"] = id;
            next[index] = line with { Id = id, Alias = original?.Alias ?? "" };
        }
        return next;
    }

    private async Task PreviewUpdateAsync(JsonElement message, bool single)
    {
        pending = null;
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或站点检测。"); return; }
        var indexes = Enumerable.Range(0, sources.Length).Where(i => sources[i].Url.Length != 0 && (!single || i == Int(message, "index"))).ToArray();
        var nextSources = sources.ToArray();
        var nextLines = lines.ToList();
        var reports = new JsonArray();
        var failures = 0;
        var protectedDrop = false;
        importing = true;
        Publish();
        try
        {
            foreach (var index in indexes)
            {
                var source = sources[index];
                var old = lines.Where(line => line.SourceKey == source.Key).ToArray();
                var report = new JsonObject { ["index"] = index, ["name"] = source.Name };
                try
                {
                    var (updated, body) = await FetchSourceAsync(source).ConfigureAwait(false);
                    var issues = new List<string>();
                    var replacement = ParseSource(updated, body, old, issues);
                    if (replacement.Length == 0) throw new InvalidDataException("订阅未返回可导入线路");
                    var drops = NeedsConfirmation(old, replacement);
                    protectedDrop |= drops;
                    nextLines.RemoveAll(line => line.SourceKey == source.Key);
                    nextLines.AddRange(replacement);
                    nextSources[index] = updated;
                    var oldIds = old.Where(line => !line.IsNotice).Select(line => line.Identity).ToHashSet();
                    var newIds = replacement.Where(line => !line.IsNotice).Select(line => line.Identity).ToHashSet();
                    report["nextName"] = updated.Name;
                    report["issues"] = JsonNodes.FromStrings(issues);
                    report["stats"] = new JsonObject
                    {
                        ["Before"] = old.Length, ["Accepted"] = replacement.Length, ["Rejected"] = issues.Count,
                        ["PreviousUnique"] = oldIds.Count, ["CurrentUnique"] = newIds.Count, ["Added"] = newIds.Except(oldIds).Count(),
                        ["Removed"] = oldIds.Except(newIds).Count(), ["Duplicates"] = replacement.Count(line => !line.IsNotice) - newIds.Count, ["Notices"] = replacement.Count(line => line.IsNotice), ["Protected"] = drops
                    };
                }
                catch (InvalidDataException error)
                {
                    sourceErrors[source.Key] = error.Message;
                    report["error"] = error.Message;
                    failures++;
                }
                reports.Add((JsonNode)report);
            }
            if (indexes.Length > failures)
                pending = new Pending(Guid.NewGuid().ToString("N"), nextSources, nextLines.ToArray(), protectedDrop);
            Intake(message, new JsonObject
            {
                ["subscriptionPreview"] = true, ["token"] = pending?.Token, ["reports"] = reports,
                ["failed"] = failures, ["protectedDrop"] = protectedDrop
            });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { importing = false; Publish(); }
    }

    private bool NeedsConfirmation(Line[] before, Line[] next)
    {
        var previous = before.Where(line => !line.IsNotice).ToArray();
        var usable = next.Where(line => !line.IsNotice).ToArray();
        var current = usable.Select(line => line.Identity).ToHashSet();
        var important = new[] { active, pinned, preferredBackup, secondaryBackup,
            ServiceLine(traffic.Google, lines, excluded), ServiceLine(traffic.AI, lines, excluded) };
        return previous.Length > 0 && (current.Count * 2 <= previous.Select(line => line.Identity).Distinct().Count() ||
            previous.Any(line => important.Contains(line.Id) && !current.Contains(line.Identity)) ||
            !previous.Select(line => line.Type).Intersect(usable.Select(line => line.Type)).Any());
    }

    private async Task CommitAsync(JsonElement message)
    {
        var stage = pending;
        if (stage is null || stage.Token != String(message, "token")) { IntakeError(message, "预览已过期，请重新预览。"); return; }
        if (stage.Protected && !Bool(message, "acceptDrop")) { IntakeError(message, "请先确认更新会移除原线路。"); return; }
        pending = null;
        await ApplySourcesAsync(stage.Sources, stage.Lines, message).ConfigureAwait(false);
    }

    private TrafficOptions UpdatedFilters(Source[] origins, Line[] nodes)
    {
        if (!traffic.Exclude.Any(label => label.StartsWith("节点/", StringComparison.Ordinal))) return traffic;
        var oldNames = sources.ToDictionary(source => source.Key, source => source.Name);
        var newNames = origins.ToDictionary(source => source.Key, source => source.Name);
        var byId = nodes.ToDictionary(line => line.Id);
        var oldLabels = lines.ToLookup(line => $"节点/{oldNames[line.SourceKey]}/{line.Name}");
        string Label(Line line) => $"节点/{newNames[line.SourceKey]}/{line.Name}";
        var newLabels = nodes.ToLookup(Label);
        var filters = new HashSet<string>();
        foreach (var label in traffic.Exclude)
        {
            if (!label.StartsWith("节点/", StringComparison.Ordinal)) { filters.Add(label); continue; }
            foreach (var old in oldLabels[label])
                if (byId.TryGetValue(old.Id, out var line) && old.Identity == line.Identity &&
                    newLabels[Label(line)].All(other => oldLabels[label].Any(before => before.Id == other.Id && before.Identity == other.Identity)))
                    filters.Add(Label(line));
        }
        return traffic with { Exclude = filters.ToArray() };
    }

    private async Task ApplySourcesAsync(Source[] nextSources, Line[] nextLines, JsonElement? message)
    {
        if (speedStop is not null || siteStop is not null) { Publish("请先结束测速或站点检测。"); return; }
        importing = true;
        Publish();
        CoreProcess? candidate = null;
        var oldTraffic = traffic;
        var applied = false;
        try
        {
            traffic = UpdatedFilters(nextSources, nextLines);
            var nextExcluded = ExcludedNodes(nextLines, nextSources);
            var nextActive = RegionalLine(nextLines, nextExcluded, traffic.Region, active);
            if (nextActive is null && nextLines.Length > 0) throw new InvalidDataException("没有可用候选，请减少过滤条件。");
            var settings = CoreSettings(nextLines, nextExcluded);
            var nextPinned = nextActive == pinned ? pinned : null;
            var previous = core;
            var reuse = previous is not null && nextActive is not null && active is not null;
            if (!reuse && nextActive is not null)
            {
                candidate = await CoreProcess.StartAsync(executable, nextLines.Select(line => line.Config).ToArray(), lifetime.Token, settings).ConfigureAwait(false);
                await candidate.SelectLineAsync(nextActive, lifetime.Token).ConfigureAwait(false);
            }
            VaultSnapshotBeforeChange("sources");
            lock (sync) SaveProfile(nextSources, nextLines, nextActive, nextPinned);
            try
            {
                if (reuse)
                    await previous!.UpdateNodesAsync(nextLines.Select(line => line.Config).ToArray(), settings,
                        routePaused ? "REJECT" : nextActive!, routePaused ? "REJECT" : active!, lifetime.Token).ConfigureAwait(false);
                else if (ownedSystemProxy && systemProxy is not null)
                {
                    if (candidate is null) await systemProxy.RestoreAsync().ConfigureAwait(false);
                    else await systemProxy.SetAsync(candidate.ProxyPort).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
            {
                traffic = oldTraffic;
                lock (sync) SaveProfile(sources, lines, active, pinned);
                throw;
            }
            lock (sync)
            {
                foreach (var source in nextSources)
                    if (!sources.Contains(source)) sourceErrors.Remove(source.Key);
                if (!reuse) core = candidate;
                if (core is null) { ownedSystemProxy = false; routePaused = false; }
                candidate = null;
                sources = nextSources;
                excluded = nextExcluded;
                lines = nextLines;
                applied = true;
                ResetSites();
                active = nextActive;
                pinned = nextPinned;
                batch = null;
                if (message.HasValue) Intake(message.Value, new JsonObject { ["done"] = true });
                generation++;
            }
            if (!reuse && previous is not null) await previous.DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsProfileError(error) || error is HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (message.HasValue) IntakeError(message.Value, error is IOException && (error.Message.StartsWith("HiProx Core", StringComparison.Ordinal) || error.InnerException is System.Net.Sockets.SocketException)
                ? error.Message : "无法应用订阅或保存配置，旧缓存仍可使用。");
            else Publish("未能更新已保存的线路。");
        }
        finally
        {
            if (!applied) traffic = oldTraffic;
            if (candidate is not null) await candidate.DisposeAsync().ConfigureAwait(false);
            importing = false;
            Publish();
        }
    }

    private void SubscriptionSettings(JsonElement message, bool save)
    {
        var index = Int(message, "index");
        if ((uint)index >= (uint)sources.Length || sources[index].Url.Length == 0) { IntakeError(message, "订阅已变化，请重试。"); return; }
        var source = sources[index];
        if (!save)
        {
            var fields = OptionsJson(source.Options);
            fields["index"] = index; fields["name"] = source.Name; fields["detectedAgent"] = source.Agent;
            Intake(message, new JsonObject { ["subscriptionRequest"] = fields });
            return;
        }
        try
        {
            var next = sources.ToArray();
            next[index] = source with { Options = ReadOptions(message), Agent = "" };
            lock (sync)
            {
                SaveProfile(next, lines, active, pinned);
                sources = next;
                pending = null;
            }
            Intake(message, new JsonObject { ["done"] = true });
        }
        catch (InvalidDataException error) { IntakeError(message, error.Message); }
        catch (Exception error) when (IsProfileError(error)) { IntakeError(message, "订阅选项保存失败。"); }
        Publish();
    }

    private void ChangeSourceRemark(JsonElement message)
    {
        var index = Int(message, "index");
        var remark = (String(message, "remark") ?? "").Trim();
        if ((uint)index >= (uint)sources.Length || remark.Length > 40 || remark.Any(char.IsControl)) return;
        var next = sources.ToArray();
        next[index] = next[index] with { Remark = remark };
        try
        {
            lock (sync)
            {
                SaveProfile(next, lines, active, pinned);
                sources = next;
                pending = null;
            }
            Publish("订阅备注已保存。");
        }
        catch (Exception error) when (IsProfileError(error)) { Publish("订阅备注未保存。"); }
    }

    private void ShareSubscription(JsonElement message)
    {
        var index = Int(message, "index");
        if ((uint)index >= (uint)sources.Length || sources[index].Url.Length == 0) return;
        var action = String(message, "action");
        if (action == "copy")
        {
            CopyRequested?.Invoke(sources[index].Url);
            return;
        }
        if (action is not ("show" or "qr")) return;
        var data = action == "qr" ? Qr(sources[index].Url) : sources[index].Url;
        if (data.Length == 0) { Publish("链接过长，请复制链接。"); return; }
        Send(new JsonObject
        {
            ["kind"] = "share", ["generation"] = generation, ["index"] = index,
            ["token"] = Int(message, "token"), ["action"] = action, ["data"] = data
        });
    }

    private static RemoteSubscriptionOptions ReadOptions(JsonElement message)
    {
        if (!message.TryGetProperty("download", out var download) || download.ValueKind == JsonValueKind.Null)
            return new RemoteSubscriptionOptions();
        if (download.ValueKind != JsonValueKind.Object) throw new InvalidDataException("下载选项无效");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (download.TryGetProperty("Headers", out var fields))
        {
            if (fields.ValueKind != JsonValueKind.Object) throw new InvalidDataException("请求头无效");
            foreach (var item in fields.EnumerateObject())
                if (item.Value.ValueKind != JsonValueKind.String || !headers.TryAdd(item.Name, item.Value.GetString()!))
                    throw new InvalidDataException("请求头无效或重复");
        }
        return RemoteSubscriptions.Validate(new RemoteSubscriptionOptions(String(download, "Mode") ?? "auto",
            String(download, "UserAgent") ?? "", headers, Bool(download, "CrossOrigin")));
    }

    private static JsonObject OptionsJson(RemoteSubscriptionOptions options)
    {
        var headers = new JsonObject();
        if (options.Headers is not null)
            foreach (var pair in options.Headers) headers[pair.Key] = pair.Value;
        return new JsonObject { ["Mode"] = options.Mode, ["UserAgent"] = options.UserAgent, ["Headers"] = headers, ["CrossOrigin"] = options.CrossOrigin };
    }

    private JsonArray SourceRows()
    {
        var rows = new JsonArray();
        foreach (var source in sources)
            rows.Add((JsonNode)new JsonObject
            {
                ["name"] = source.Name, ["remark"] = source.Remark, ["remote"] = source.Url.Length != 0, ["hours"] = source.Url.Length == 0 ? 0 : source.Hours,
                ["usage"] = source.Usage, ["percent"] = source.Percent, ["expires"] = source.Expiry?.ToUnixTimeSeconds(),
                ["time"] = source.Updated?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), ["error"] = sourceErrors.GetValueOrDefault(source.Key)
            });
        return rows;
    }

    private void OfferRemoval(JsonElement message)
    {
        var index = Int(message, "index");
        if ((uint)index >= (uint)sources.Length) return;
        var source = sources[index];
        removal = (++removalSequence, source.Key);
        Send(new JsonObject
        {
            ["kind"] = "removeConfirmation", ["id"] = removalSequence, ["name"] = source.Name,
            ["impact"] = $"将移除该来源的 {lines.Count(line => line.SourceKey == source.Key)} 条线路。"
        });
    }

    private async Task ConfirmRemovalAsync(JsonElement message)
    {
        if (removal is not { } value || value.Request != Int(message, "id")) return;
        removal = null;
        if (!Bool(message, "accepted")) return;
        await ApplySourcesAsync(sources.Where(source => source.Key != value.Key).ToArray(),
            lines.Where(line => line.SourceKey != value.Key).ToArray(), null).ConfigureAwait(false);
    }

    private void IntakeError(JsonElement message, string error) => Intake(message, new JsonObject { ["error"] = error });
}
