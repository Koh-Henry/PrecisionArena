using System;

namespace PrecisionArena.Ranked;

public sealed record TimingRules(int Version, int RenderMarginTicks, int JitterTicks, int CapTicks, int MaxAgeTicks, int PingIntervalMs, int PingWindow)
{
    public static TimingRules V1 { get; } = new(1, 2, 2, 18, 60, 250, 8);

    /// <summary>The shot compensation window: min(rtt + M + J, Cap).</summary>
    public int Window(int rttTicks) => Math.Min(rttTicks + RenderMarginTicks + JitterTicks, CapTicks);

    /// <summary>How long the round waits for late shots at its end: min(rtt + M + J, MaxAge).</summary>
    public int EndWait(int rttTicks) => Math.Min(rttTicks + RenderMarginTicks + JitterTicks, MaxAgeTicks);
}
