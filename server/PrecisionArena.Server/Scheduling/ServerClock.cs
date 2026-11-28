using System;
using System.Diagnostics;

namespace PrecisionArena.Server;

/// <summary>The server's monotonic clock in microseconds. Every ranked time (arrivals, pings, round advances) comes from it.</summary>
public static class ServerClock
{
    private const long MicrosPerSecond = 1_000_000;

    /// <summary>Stopwatch ticks converted to microseconds with exact integer maths, flooring.</summary>
    public static long NowUs => (long)((Int128)Stopwatch.GetTimestamp() * MicrosPerSecond / Stopwatch.Frequency);
}
