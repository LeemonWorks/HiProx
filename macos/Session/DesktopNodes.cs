using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using QRCoder;

namespace HiProx.PhaseOne;

public sealed partial class DesktopSession
{
    private static readonly Dictionary<string, string> Areas = new()
    {
        {"香港",@"香港|🇭🇰|Hong[ -]?Kong|\bHKT?(?=\d|\b)"},
        {"日本",@"日本|🇯🇵|Japan|东京|\bJP(?=\d|\b)"},
        {"美国",@"美国|美國|🇺🇸|\bUSA?(?=\d|\b)|United States"},
        {"新加坡",@"新加坡|狮城|🇸🇬|Singapore|\bSG(?=\d|\b)"},
        {"台湾",@"台湾|台灣|臺灣|🇹🇼|Taiwan|\bTW(?=\d|\b)"},
        {"韩国",@"韩国|韓國|🇰🇷|Korea|\bKR(?=\d|\b)"},
        {"英国",@"英国|🇬🇧|London|\bUK\b"},
        {"马来西亚","马来西亚|🇲🇾|Malaysia"},
        {"越南","越南|🇻🇳|Vietnam"},
        {"德国","德国|🇩🇪|Germany"},
        {"加拿大","加拿大|🇨🇦|Canada"},
        {"法国","法国|🇫🇷|France"},
        {"澳大利亚","澳大利亚|澳洲|🇦🇺|Australia"}
    };

    private static string RegionOf(string name) =>
        Areas.FirstOrDefault(pair => Regex.IsMatch(name, pair.Value, RegexOptions.IgnoreCase)).Key ?? "其他";

    private static string Qr(string text)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M, forceUtf8: true);
            using var code = new PngByteQRCode(data);
            return Convert.ToBase64String(code.GetGraphic(8));
        }
        catch (QRCoder.Exceptions.DataTooLongException) { return ""; }
    }

    private async Task NodeCommandAsync(string op, JsonElement message)
    {
        var index = Array.FindIndex(lines, line => line.Id == String(message, "id"));
        if (index < 0) { IntakeError(message, "节点已变化，请重新打开。"); return; }
        var line = lines[index];
        if (op == "nodeRemark")
        {
            var alias = String(message, "remark")?.Trim() ?? "";
            if (alias.Length > 40 || alias.Any(char.IsControl)) { Publish("线路备注无效。"); return; }
            var next = lines.ToArray();
            next[index] = line with { Alias = alias };
            lock (sync)
            {
                SaveProfile(sources, next, active, pinned);
                lines = next;
                pending = null;
            }
            Publish("线路备注已保存。");
            return;
        }
        if (op == "nodeDelete")
        {
            if (sources.Any(s => s.Key == line.SourceKey && s.Url.Length > 0) ||
                lines.Count(other => other.SourceKey == line.SourceKey) <= 1)
            {
                IntakeError(message, "只可单独删除本地来源中的非最后一个节点。");
                return;
            }
            pending = null;
            await ApplySourcesAsync(EditedOrigins(line.SourceKey), lines.Where(item => item.Id != line.Id).ToArray(), message).ConfigureAwait(false);
            return;
        }
        var node = JsonNodes.FromMap(line.Config);
        node["name"] = line.Name;
        var text = new JsonObject { ["proxies"] = new JsonArray(node) }.ToJsonString();
        if (op == "nodeCopy") { CopyRequested?.Invoke(text); return; }
        var data = new JsonObject { ["text"] = text };
        if (op == "nodeShare") data["qr"] = Qr(text);
        Intake(message, data);
    }

    private Source[] EditedOrigins(string key) => sources.Select(source =>
        source.Key == key ? source with { OriginalBody = null, Integrity = null } : source).ToArray();

    private async Task PreviewNodeEditAsync(JsonElement message, JsonElement items, string id)
    {
        var index = Array.FindIndex(lines, line => line.Id == id);
        if (index < 0 || items.GetArrayLength() != 1 || Bool(items[0], "remote") ||
            sources.Any(s => s.Key == lines[index].SourceKey && s.Url.Length > 0))
        {
            IntakeError(message, "请选择单个本地节点。");
            return;
        }
        try
        {
            var result = SubscriptionImport.Parse(String(items[0], "text") ?? "");
            if (result.Lines.Count != 1 || result.Errors.Count != 0) throw new InvalidDataException("请提供一个有效节点。");
            var checkedNodes = result.Lines.ToList();
            var issues = new List<string>();
            await CheckImportAsync(checkedNodes, issues).ConfigureAwait(false);
            if (issues.Count != 0) throw new InvalidDataException(issues[0]);
            var definition = checkedNodes.Single();
            var next = lines.ToArray();
            var name = definition["name"].ToString()!;
            var type = definition["type"].ToString()!;
            next[index] = new Line(id, name, type, new(definition) { ["name"] = id }, lines[index].SourceKey, lines[index].Alias);
            if (next[index].Identity != lines[index].Identity)
            {
                id = $"M{++lineNumber}";
                next[index].Config["name"] = id;
                next[index] = next[index] with { Id = id, Alias = "" };
            }
            pending = new Pending(Guid.NewGuid().ToString("N"), EditedOrigins(lines[index].SourceKey), next, false);
            var row = new JsonObject { ["id"] = id, ["name"] = name, ["type"] = type, ["region"] = next[index].Region };
            Intake(message, new JsonObject { ["token"] = pending.Token, ["rows"] = new JsonArray(row), ["errors"] = new JsonArray() });
        }
        catch (InvalidDataException error) { IntakeError(message, error.Message); }
    }
}
