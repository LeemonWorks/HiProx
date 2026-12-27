using System.Net.Sockets;

namespace HiProx.PhaseOne;

// Portable portions of the desktop exit engine: probe/sample shapes, the per-host exit book
// and the per-line stability record. Keeping them free of UI types lets the session reuse them
// without touching the Windows Shell.
internal enum ExitKind { Baseline, Same, AddressChanged, FamilyChanged, RouteBaseline, Failed, Gap }

internal sealed record ExitProbe(string Host, string State, int Ms, string Ip = "", string Region = "");

internal sealed record ExitSample(DateTime At, IPAddress? Address, string State, string Region)
{
    public string Ip => Address?.ToString() ?? "";

    public string Family => Address?.AddressFamily switch
    {
        AddressFamily.InterNetwork => "IPv4",
        AddressFamily.InterNetworkV6 => "IPv6",
        _ => ""
    };
}

internal sealed record ExitObservation(DateTime At, string Ip, string Region, string Provider, string Asn);

internal sealed class ExitEvent
{
    public DateTime Time { get; set; }
    public string Host { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Region { get; set; } = "";
    public string Route { get; set; } = "";
    public string Kind { get; set; } = "";
    public string PreviousIp { get; set; } = "";
    public string PreviousRoute { get; set; } = "";
    public string RouteKey { get; set; } = "";
}

// Same rules as the desktop build: only changes are recorded, one row per host and kind.
internal sealed class ExitBook
{
    public List<ExitEvent> Events { get; } = new();
    public Dictionary<string, int> Changes { get; } = new(StringComparer.Ordinal);
    public DateTime Day { get; set; }
    public int Limit { get; set; } = 60;

    public string Observe(ExitProbe sample, string route, DateTime now, string routeKey = "")
    {
        if (sample.Ip.Length == 0) return "";
        if (Day != now.Date) { Changes.Clear(); Day = now.Date; }
        var old = Events.FirstOrDefault(item => item.Host == sample.Host);
        var changedRoute = old is not null && (old.RouteKey.Length != 0 && routeKey.Length != 0
            ? old.RouteKey != routeKey
            : old.Route != route);
        var kind = old is null ? "首次观察"
            : changedRoute ? "线路变化"
            : old.Ip == sample.Ip ? ""
            : old.Ip.Contains(':') != sample.Ip.Contains(':') ? "地址族变化"
            : "出口变化";
        if (kind == "出口变化") Changes[sample.Host] = Changes.GetValueOrDefault(sample.Host) + 1;
        if (kind.Length != 0)
        {
            Events.Insert(0, new ExitEvent
            {
                Time = now, Host = sample.Host, Ip = sample.Ip, Region = sample.Region, Route = route, Kind = kind,
                PreviousIp = old?.Ip ?? "", PreviousRoute = old?.Route ?? "", RouteKey = routeKey
            });
            var excess = Events.Where(item => item.Host == sample.Host).Skip(Limit).FirstOrDefault();
            if (excess is not null) Events.Remove(excess);
        }
        return kind;
    }
}

internal sealed class ExitDay
{
    public DateTime Day { get; set; }
    public int N { get; set; }
    public int Good { get; set; }
    public long Sum { get; set; }
    public long Delta { get; set; }
    public int Pairs { get; set; }
    public int Sites { get; set; }
    public int Reached { get; set; }
    public int Observations { get; set; }
}

// Seven-day quality and exit history for one imported node, keyed by the node signature so a
// re-import keeps its record.
internal sealed class StabilityRecord
{
    public List<ExitDay> Days { get; set; } = new();
    public List<ExitObservation> Exits { get; set; } = new();
    public List<DateTime> Changes { get; set; } = new();
    public DateTime LastSeen { get; set; }
    public DateTime LastFailure { get; set; }
    internal bool Recovered(DateTime now, int minutes, int successes) => LastFailure == default ||
        now - LastFailure >= TimeSpan.FromMinutes(minutes) && RecoveredCount >= successes;

    public int RecoveredCount { get; set; }
    public int? Score { get; private set; }
    public int Attempts { get; private set; }
    public int Success { get; private set; }
    public int Jitter { get; private set; }
    public int Mean { get; private set; }
    public int Services { get; private set; }
    public int IpSamples { get; private set; }
    public int SiteRate { get; private set; }
    private int previous;

    private ExitDay Day(DateTime at)
    {
        var day = Days.LastOrDefault(item => item.Day == at.Date);
        if (day is not null) return day;
        day = new ExitDay { Day = at.Date };
        Days.Add(day);
        return day;
    }

    public void Refresh(DateTime at)
    {
        Days.RemoveAll(item => item.Day < at.Date.AddDays(-6) || item.Day > at.Date);
        Changes.RemoveAll(item => item < at.AddDays(-7));
        Attempts = Days.Sum(item => item.N);
        Success = Days.Sum(item => item.Good);
        Services = Days.Sum(item => item.Sites);
        IpSamples = Days.Sum(item => item.Observations);
        SiteRate = Services == 0 ? 0 : (int)Math.Round(100.0 * Days.Sum(item => item.Reached) / Services);
        var pairs = Days.Sum(item => item.Pairs);
        Mean = (int)(Days.Sum(item => item.Sum) / Math.Max(1, Success));
        Jitter = (int)(Days.Sum(item => item.Delta) / Math.Max(1, pairs));
        if (Attempts < 3) { Score = null; return; }
        if (Success == 0) { Score = 0; return; }
        double weighted = 35.0 * Success / Attempts, weights = 35;
        if (Success > 0) { weighted += 10.0 * 200 / (200 + Mean); weights += 10; }
        if (pairs > 0) { weighted += 15.0 * 100 / (100 + Jitter); weights += 15; }
        if (Services > 0) { weighted += .15 * SiteRate; weights += 15; }
        if (IpSamples > 1) { weighted += 25.0 / (1 + Changes.Count); weights += 25; }
        Score = (int)Math.Round(100 * weighted / weights);
    }

    public void Sample(int ms, DateTime at)
    {
        var day = Day(at);
        day.N++;
        if (ms > 0)
        {
            day.Good++;
            day.Sum += ms;
            if (previous > 0) { day.Delta += Math.Abs(ms - previous); day.Pairs++; }
        }
        previous = ms;
        if (LastFailure != default) RecoveredCount = ms > 0 ? Math.Min(10, RecoveredCount + 1) : 0;
        Refresh(at);
    }

    public void Service(bool ok, DateTime at)
    {
        var day = Day(at);
        day.Sites++;
        if (ok) day.Reached++;
        Refresh(at);
    }

    public void ResetExits()
    {
        Changes.Clear();
        Exits.Clear();
        LastSeen = default;
        foreach (var day in Days) day.Observations = 0;
        Refresh(DateTime.UtcNow);
    }

    public bool Observe(ExitObservation next)
    {
        var prior = Exits.FirstOrDefault();
        var changed = prior is not null && prior.Ip != next.Ip;
        if (changed) Changes.Add(next.At);
        if (prior is null || changed)
        {
            Exits.Insert(0, next);
            if (Exits.Count > 60) Exits.RemoveAt(60);
        }
        else if (next.Asn.Length != 0) Exits[0] = next with { At = prior.At };
        Day(next.At).Observations++;
        LastSeen = next.At;
        Refresh(next.At);
        return changed;
    }
}
