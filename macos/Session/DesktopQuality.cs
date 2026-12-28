using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace HiProx.PhaseOne;

// Keep the 5.1.2 histogram boundaries and adjacent-pair jitter within each UTC bin.
internal record struct MonitorBucket(int Total, int Ok, long Sum, int Min, int Max, int Last = 0, long Variation = 0, int[]? Histogram = null)
{
    // Log-spaced buckets keep 30-day history bounded. Publish the upper percentile boundary.
    public static readonly int[] Bounds = { 20, 40, 60, 80, 100, 125, 150, 180, 220, 260, 300, 360, 450, 550, 700, 900, 1200, 1500, 1800, 2200, 3000, 4500, 6000, 9000, 12000, 20000, 60000 };
    public MonitorBucket Add(int ms)
    {
        if (Total == int.MaxValue) return this;
        if (ms <= 0) return this with { Total = Total + 1 };
        int[] hist = Histogram == null ? new int[Bounds.Length] : (int[])Histogram.Clone();
        int index = Array.FindIndex(Bounds, n => ms <= n);
        if (index >= 0) hist[index]++;
        return new(Total + 1, Ok + 1, Sum + ms, Ok == 0 ? ms : Math.Min(Min, ms), Math.Max(Max, ms), ms, Variation + (Last > 0 ? Math.Abs(ms - Last) : 0), hist);
    }
}


internal sealed record QualitySeries(string Name, long Latest, Dictionary<long, MonitorBucket>[] Bins);

[JsonSerializable(typeof(Dictionary<string, QualitySeries>))]
internal partial class QualityJson : JsonSerializerContext { }

public sealed partial class DesktopSession
{
    public IProfileStore? QualityStore { get; init; }
    private static readonly int[] Hours = [1, 6, 24], BinCounts = [24, 28, 30];
    private Dictionary<string, QualitySeries> qualityHistory = new();
    private bool qualityDirty, qualityBlocked;
    private string qualityError = "";
    private int catalogVersion;

    private void LoadQuality()
    {
        try
        {
            if (QualityStore?.Load() is not { } data) return;
            var saved = data.Deserialize(QualityJson.Default.DictionaryStringQualitySeries);
            var hour = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600;
            if (saved is null || saved.Count > 3201) throw new InvalidDataException();
            foreach (var (key, series) in saved)
            {
                if (series?.Bins is not { Length: 3 } || series.Name is null || series.Latest > hour ||
                    series.Latest / 24 <= hour / 24 - 30 || series.Bins.Any(bin => bin is null ||
                    bin.Values.Any(b => b.Histogram != null && b.Histogram.Length != MonitorBucket.Bounds.Length))) continue;
                TrimBins(series, hour);
                qualityHistory[key] = series;
            }
        }
        catch (Exception error) when (IsProfileError(error))
        {
            qualityBlocked = true;
            qualityError = "无法读取监控历史，仅显示本次运行的数据。";
        }
    }

    private Task? qualityWriter;
    private async Task WriteQualityAsync(JsonObject data)
    {
        try { await Task.Run(() => QualityStore!.Save(data)).ConfigureAwait(false); qualityError = ""; }
        catch (Exception error) when (IsProfileError(error))
        { qualityError = "监控历史未保存，将重试。"; qualityDirty = true; }
    }

    private void SaveQuality()
    {
        if (!qualityDirty || qualityBlocked || QualityStore is null || qualityWriter is { IsCompleted: false }) return;
        try
        {
            var snapshot = JsonSerializer.SerializeToNode(qualityHistory, QualityJson.Default.DictionaryStringQualitySeries)!.AsObject();
            qualityDirty = false;
            qualityWriter = WriteQualityAsync(snapshot);
        }
        catch (Exception error) when (IsProfileError(error)) { qualityError = "监控历史未保存。"; }
    }

    private static void TrimBins(QualitySeries series, long hour)
    {
        for (int i = 0; i < Hours.Length; i++)
        {
            var bins = series.Bins[i];
            var last = hour / Hours[i];
            foreach (var slot in bins.Keys.Where(k => k > last || k <= last - BinCounts[i]).ToArray()) bins.Remove(slot);
        }
    }

    internal void SampleQuality(string key, string name, long hour, int ms)
    {
        if (!qualityHistory.TryGetValue(key, out var series))
        {
            if (qualityHistory.Count >= 3200 + (qualityHistory.ContainsKey("") ? 1 : 0))
                qualityHistory.Remove(qualityHistory.Where(pair => pair.Key.Length > 0).MinBy(pair => pair.Value.Latest).Key);
            qualityHistory[key] = series = new(name, hour, [new(), new(), new()]);
            catalogVersion++;
        }
        else if (series.Latest != hour || series.Name != name)
        {
            if (series.Name != name) catalogVersion++;
            TrimBins(series, hour);
            qualityHistory[key] = series = series with { Name = name, Latest = hour };
        }
        for (int i = 0; i < Hours.Length; i++)
        {
            var bins = series.Bins[i];
            long slot = hour / Hours[i];
            bins[slot] = bins.GetValueOrDefault(slot).Add(ms);
        }
        qualityDirty = true;
    }

    internal JsonObject MonitorStats()
    {
        var range = statsDays switch { 1 => 0, 7 => 1, _ => 2 };
        int hours = Hours[range], count = BinCounts[range];
        long last = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / (hours * 3600);
        var bins = qualityHistory.GetValueOrDefault(statsKey)?.Bins[range];
        var points = new JsonArray();
        var catalog = new JsonArray();
        foreach (var pair in qualityHistory.Where(p => p.Key.Length > 0).OrderBy(p => p.Value.Name))
            catalog.Add((JsonNode)new JsonObject { ["key"] = pair.Key, ["name"] = pair.Value.Name });
        long pairs = 0, variation = 0;
        var histogram = new long[MonitorBucket.Bounds.Length];
        for (long slot = last - count + 1; slot <= last; slot++)
        {
            var sample = bins?.GetValueOrDefault(slot) ?? default;
            points.Add((JsonNode)new JsonObject
            {
                ["time"] = slot * hours * 3600,
                ["total"] = sample.Total,
                ["ok"] = sample.Ok,
                ["sum"] = sample.Sum,
                ["min"] = sample.Min,
                ["max"] = sample.Max
            });
            if (sample.Histogram is null) continue;
            for (int i = 0; i < histogram.Length; i++) histogram[i] += sample.Histogram[i];
            pairs += Math.Max(0, sample.Ok - 1);
            variation += sample.Variation;
        }
        int? Percentile(double ratio)
        {
            long target = (long)Math.Ceiling(histogram.Sum() * ratio);
            if (target <= 0) return null;
            for (int i = 0; i < histogram.Length; i++)
                if ((target -= histogram[i]) <= 0) return MonitorBucket.Bounds[i];
            return null;
        }
        return new JsonObject
        {
            ["request"] = statsRequest,
            ["key"] = statsKey,
            ["days"] = statsDays,
            ["hours"] = hours,
            ["points"] = points,
            ["lines"] = catalog,
            ["catalog"] = catalogVersion,
            ["error"] = qualityError,
            ["p50"] = Percentile(.5),
            ["p95"] = Percentile(.95),
            ["jitter"] = statsKey.Length > 0 && pairs > 0 ? JsonValue.Create(Math.Round((double)variation / pairs)) : null
        };
    }
}
