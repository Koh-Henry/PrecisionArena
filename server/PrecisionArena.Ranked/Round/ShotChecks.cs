using System;

namespace PrecisionArena.Ranked;

/// <summary>What the game says about one shot: the target it fired at and that target's clock on the frame it fired.</summary>
public readonly record struct RankedShotClaim(long RoundId, int Sequence, int TargetId, int TargetTick, int X, int Y);

/// <summary>
/// The numbers one shot is checked on. ServerClock is the active target's server clock when the shot arrived, and
/// RoundTickBase is that target's first round tick (B_k).
/// </summary>
public readonly record struct ShotFacts(
    bool RoundMatches,
    int Sequence,
    int LastSequence,
    int TargetId,
    int ActiveTargetId,
    int TargetTick,
    int StartTick,
    int ServerClock,
    int RoundTickBase,
    int MaxAgeTicks,
    int DurationTicks)
{
    internal int NextSequence => RoundMatches ? Math.Max(Sequence, LastSequence) : LastSequence;
    internal int RoundTick => RoundTickBase + TargetTick;
    internal int Age => ServerClock - TargetTick;
    internal int HitCharge(int window) => Math.Max(0, Age - window);
}

public static class ShotChecks
{
    /// <summary>The first failing check's reason, or null when the shot goes to the simulation. The order is binding (spec "Shots").</summary>
    public static string? FirstFailure(in ShotFacts f)
    {
        // Widened so no claimed tick can overflow the age or the round tick.
        long age = (long)f.ServerClock - f.TargetTick;

        if (!f.RoundMatches)
        {
            return RankedRejectReasons.WrongRound;
        }

        if (f.Sequence <= f.LastSequence)
        {
            return RankedRejectReasons.SequenceNotIncreasing;
        }

        if (f.TargetId != f.ActiveTargetId)
        {
            return RankedRejectReasons.Stale;
        }

        if (f.TargetTick < f.StartTick)
        {
            return RankedRejectReasons.NotShown;
        }

        if (age < 1)
        {
            return RankedRejectReasons.Future;
        }

        if (age > f.MaxAgeTicks)
        {
            return RankedRejectReasons.Late;
        }

        if ((long)f.RoundTickBase + f.TargetTick >= f.DurationTicks)
        {
            return RankedRejectReasons.AfterEnd;
        }

        return null;
    }
}
