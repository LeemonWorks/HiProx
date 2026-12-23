using HiProx.PhaseOne;

// Bind the original Windows QualityRanking.cs to the Mac session's measurements.
partial class Engine
{
    internal sealed record Line(Quality Q, StabilityRecord Track, double? Speed);
    internal (string Mode, int OrdinarySeconds) Strategy { get; set; }
    private static DateTime Now => DateTime.UtcNow;

    internal Engine() => readFreshSpeed = line => line.Speed;
    internal double? Gain(Line current, Line candidate, DateTime now) => OptimizationGain(current, candidate, now);
}
