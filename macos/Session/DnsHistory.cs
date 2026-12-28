namespace HiProx.PhaseOne;

sealed class DnsHistory
{
    readonly Queue<DnsReading> recent = new();
    public int Failures;
    public DnsReading Add(DnsReading r)
    {
        if (recent.Count == 12) recent.Dequeue();
        recent.Enqueue(r);
        Failures = r.Error == "" ? 0 : Failures + 1;
        var good = recent.Where(x => x.Error == "").ToArray();
        var rate = 100 * good.Length / recent.Count;
        int jitter = good.Length < 2 ? 0 : (int)good.Skip(1).Zip(good, (x, y) => Math.Abs(x.Ms - y.Ms)).Average();
        var score = r.Error != "" ? 0 : rate * .30 + 30.0 * 300 / (300 + r.Connect) + 20.0 * 60 / (60 + r.Ms) + 15.0 * 40 / (40 + jitter) +
         5.0 * 100 / (100 + (good.Length == 0 ? 0 : good.Average(x => x.Ms)));
        return r with { Score = Math.Round(score, 1), Rate = rate, Jitter = jitter, Failures = Failures };
    }
    internal static string? Choose(IEnumerable<DnsReading> readings, string previous, int failures)
    {
        var best = readings.Where(r => r.Error == "").OrderByDescending(r => r.Score).FirstOrDefault();
        var old = readings.FirstOrDefault(x => x.Server == previous);
        if (old != null && (old.Error != "" ? failures < 3 : best != null && best.Score < old.Score + 10)) return previous;
        return best?.Server;
    }
}
