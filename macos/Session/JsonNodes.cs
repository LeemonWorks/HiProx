using System.Text.Json.Nodes;

namespace HiProx.PhaseOne;

// Build outbound JSON as nodes: no reflection over anonymous or constructor-bound shapes is needed.
internal static class JsonNodes
{
    public static JsonValue? Value(int? value) => value is null ? null : JsonValue.Create(value.Value);

    public static JsonValue? Value(DateTime? value) => value is null ? null : JsonValue.Create(value.Value);

    public static JsonObject FromMap(IReadOnlyDictionary<string, object> map)
    {
        var json = new JsonObject();
        foreach (var pair in map) json[pair.Key] = FromValue(pair.Value);
        return json;
    }

    public static JsonArray FromMaps(IEnumerable<Dictionary<string, object>> maps)
    {
        var json = new JsonArray();
        foreach (var map in maps) json.Add((JsonNode?)FromMap(map));
        return json;
    }

    public static JsonArray FromStrings(IEnumerable<string> values)
    {
        var json = new JsonArray();
        // Pin the non-generic overload: the generic Add<T> goes through the reflection converter.
        foreach (var value in values) json.Add((JsonNode?)JsonValue.Create(value));
        return json;
    }

    // Imported nodes only carry the scalar, list and map forms the converter validates.
    private static JsonNode? FromValue(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        IReadOnlyDictionary<string, object> map => FromMap(map),
        System.Collections.IEnumerable list => FromList(list),
        _ => throw new InvalidOperationException("节点配置值类型不受支持")
    };

    // Lists keep their element kinds (for example the integer WireGuard reserved bytes).
    private static JsonArray FromList(System.Collections.IEnumerable list)
    {
        var json = new JsonArray();
        foreach (var item in list) json.Add((JsonNode?)FromValue(item));
        return json;
    }
}
