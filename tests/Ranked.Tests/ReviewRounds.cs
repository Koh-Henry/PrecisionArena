using System;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.Tests;

/// <summary>Completed rounds with chosen hit times and aim, for the review rules.</summary>
internal static class ReviewRounds
{
    /// <summary>
    /// Hits targets 0 to hits - 1 at tick(k) of each target's life, offset(k) units right of its centre, then lets the
    /// round run out. The harness pings take 30 ms, so a shot aged over 8 ticks starts the next target late.
    /// </summary>
    public static RankedRoundRecord Play(int hits, Func<int, int> tick, Func<int, int> offset, int age = 6)
    {
        var h = RoundHarness.Running();
        int roundTick = 0;
        for (int k = 0; k < hits; k++)
        {
            roundTick = h.ShotAt(k, tick(k), age, offset(k)).OfType<TargetSpawnedEvent>().Single().RoundTick;
        }

        h.AdvanceToClock(hits, Ruleset.ChaosClickV1.DurationTicks - roundTick + TimingRules.V1.MaxAgeTicks);
        return h.Round.Record;
    }

    /// <summary>40 to 89 ticks, spread by about 22%.</summary>
    public static int VariedTick(int k) => 40 + (k * 17 % 50);

    /// <summary>0 to 24 of the 32 units in a radius, with a median near 12.</summary>
    public static int VariedOffset(int k) => k * 7 % 25;

    public static RankedRoundRecord Varied() => Play(60, VariedTick, VariedOffset);
}
