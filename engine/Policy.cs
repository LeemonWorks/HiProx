using System;
using System.Collections.Generic;

public class Quality
{
    private const int SampleLimit = 20;
    private const int HistoryLimit = 40;
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(90);
    private readonly Queue<(int Ms, DateTime At)> samples = new(HistoryLimit);
    private long firstCurrentSample = 1;
    private int failures;
    private int lastMs,previousMs,olderMs;
    private int manualMedian;
    private DateTime manualAt;
    public int DisplayMs => manualAt!=default ? manualMedian : RecentLatency;
    private DateTime lastAt;

    public void Add(int ms, DateTime now) => Add(ms, now, false);

    internal void Add(int ms, DateTime now, bool confirmed)
    {
        SampleCount++;
        if(ms<=0)LastFailureSample=SampleCount;
        manualAt=default;
        if(now<lastAt||now-lastAt>Freshness)
        {
            if(now<lastAt)firstCurrentSample=SampleCount;
            olderMs=previousMs=0;
            failures=0;
            ConsecutiveSuccesses=ConfirmedFailures=0;
        }
        else{olderMs=previousMs;previousMs=lastMs;}
        ConsecutiveSuccesses=ms>0?Math.Min(10,ConsecutiveSuccesses+1):0;
        ConfirmedFailures=ms<=0&&confirmed?Math.Min(10,ConfirmedFailures+1):0;
        if (samples.Count == HistoryLimit)
            samples.Dequeue();
        samples.Enqueue((Math.Max(0, ms), now));

        if (ms > 0)
            failures = 0;
        else if (failures < int.MaxValue)
            failures++;

        lastMs = ms;
        lastAt = now;
    }

    public int Score
    {
        get
        {
            int successes = 0;
            int previousSuccess = 0;
            long totalLatency = 0;
            long totalVariation = 0;
            int sampleCount = Math.Min(samples.Count, SampleLimit);
            int skip = samples.Count - sampleCount;

            foreach (var (ms, _) in samples)
            {
                if (skip > 0)
                {
                    skip--;
                    continue;
                }
                if (ms <= 0)
                    continue;

                if (successes > 0)
                    totalVariation += Math.Abs((long)ms - previousSuccess);
                totalLatency += ms;
                previousSuccess = ms;
                successes++;
            }

            if (successes == 0)
                return 0;

            double latency = (double)totalLatency / successes;
            double variation = successes > 1 ? (double)totalVariation / (successes - 1) : 0;
            // Success rate contributes 60 points, mean latency 30, and variation 10.
            return (int)(60.0 * successes / sampleCount
                + 30 * 200 / (200 + latency)
                + 10 * 100 / (100 + variation));
        }
    }

    public int[] History => samples.Select(sample => sample.Ms).ToArray();
    internal IEnumerable<int> Recent(DateTime now, TimeSpan window) =>
        samples.Skip((int)Math.Clamp(firstCurrentSample - (SampleCount - samples.Count + 1), 0, samples.Count))
            .TakeLast(SampleLimit).Where(sample => sample.At <= now && now - sample.At <= window)
            .Select(sample => sample.Ms);
    internal int RecentLatency => olderMs <= 0 || previousMs <= 0 || lastMs <= 0 ? lastMs :
        Math.Max(Math.Min(lastMs, previousMs), Math.Min(Math.Max(lastMs, previousMs), olderMs));
    public int ConsecutiveSuccesses {get;private set;}
    internal void SetManualMedian(int ms,DateTime now){ manualMedian=ms;manualAt=now; }
    public DateTime DisplayAt => manualAt!=default?manualAt:lastAt;
    internal void ResetFailureStreak(){failures=ConfirmedFailures=ConsecutiveSuccesses=0;olderMs=previousMs=lastMs=0;lastAt=manualAt=default;firstCurrentSample=SampleCount+1;}
    internal long SampleCount {get;private set;}
    internal long LastFailureSample {get;private set;}
    public int Failures { get { return failures; } }
    public int LastMs { get { return lastMs; } }
    public DateTime LastAt { get { return lastAt; } }
    internal int ConfirmedFailures { get; private set; }
    internal bool Failed(DateTime now,int needed) =>
        ConfirmedFailures >= needed && now >= lastAt && now - lastAt <= Freshness;

    public bool Ready(DateTime now)
    {
        return lastMs > 0 && now >= lastAt && now - lastAt <= Freshness;
    }
}

public class Policy
{
    private const int ImprovementSamples = 3;
    public void Protect(DateTime selected,int minutes) => nextOptimization=selected.AddMinutes(minutes);
    private DateTime nextOptimization;
    private Quality challenger;
    private long activeSample, challengerSample;
    private DateTime lastImprovement;
    private int improvements;

    internal void Selected(DateTime now,int minutes=2)
    {
        nextOptimization = now.AddMinutes(minutes);
        ResetImprovement();
    }

    internal void ResetImprovement()
    {
        challenger = null;
        activeSample = challengerSample = 0;
        lastImprovement = default;
        improvements = 0;
    }

    internal bool CanOptimize(DateTime now) => now >= nextOptimization;

    internal bool Improved(Quality active, Quality candidate, DateTime now)
    {
        if (!CanOptimize(now) || candidate == null)
        {
            ResetImprovement();
            return false;
        }
        if (challenger != candidate)
        {
            ResetImprovement();
            challenger = candidate;
        }
        if (improvements != 0 && (active.LastFailureSample > activeSample || candidate.LastFailureSample > challengerSample))
        {
            ResetImprovement();
            challenger = candidate;
        }
        var observed = active.LastAt < candidate.LastAt ? active.LastAt : candidate.LastAt;
        if (active.SampleCount != activeSample && candidate.SampleCount != challengerSample
            && (lastImprovement == default || observed >= lastImprovement.AddSeconds(5)))
        {
            activeSample = active.SampleCount;
            challengerSample = candidate.SampleCount;
            lastImprovement = observed;
            improvements++;
        }
        return improvements >= ImprovementSamples;
    }

    public string Pick(string current, Dictionary<string, Quality> nodes, DateTime now)
    {
        if (nodes == null || nodes.Count == 0)
            return current;

        Quality active;
        if (!string.IsNullOrEmpty(current)
            && (!nodes.TryGetValue(current, out active) || active == null || !active.Failed(now, 3)))
            return current;

        return BestReady(current, nodes, now) ?? current;
    }

    private static string BestReady(string current, Dictionary<string, Quality> nodes, DateTime now)
    {
        string best = null;
        int bestScore = 0;
        foreach (KeyValuePair<string, Quality> node in nodes)
        {
            if (string.IsNullOrEmpty(node.Key)
                || (!string.IsNullOrEmpty(current) && nodes.Comparer.Equals(node.Key, current))
                || node.Value == null || !node.Value.Ready(now))
                continue;

            int score = node.Value.Score;
            if (score > bestScore || (score == bestScore
                && (best == null || string.CompareOrdinal(node.Key, best) < 0)))
            {
                best = node.Key;
                bestScore = score;
            }
        }
        return best;
    }
}
