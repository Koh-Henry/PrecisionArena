using System;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Re-runs a finished round's own replay. Never throws: a replay the runner rejects becomes a failed report, so the round still gets its result.</summary>
public static class ReplaySelfCheck
{
    public static ReplayReport Run(ReplayRecord replay)
    {
        ArgumentNullException.ThrowIfNull(replay);
        try
        {
            return ReplayRunner.Run(replay);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ReplayReport(new[] { $"self-check: the replay was rejected ({ex.GetType().Name}: {ex.Message})" });
        }
    }
}
