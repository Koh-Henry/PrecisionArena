using System;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.Tests;

/// <summary>Deterministic ranked round records, played through <see cref="RoundHarness"/>.</summary>
internal static class RankedScenarios
{
    private const int MissDx = 40;

    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    public static RankedRoundRecord Get(string name) => name switch
    {
        "completed" => CompletedWithCharges(),
        "sparseCompleted" => SparseCompletedWithCharges(),
        "abortedInCountdown" => AbortedInCountdown(),
        "abortedMidRound" => AbortedMidRound(),
        "withRejections" => WithRejections(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown scenario."),
    };

    /// <summary>
    /// Target k is hit at t = 40, aged 6 for even k and 12 for odd k; every fifth target is missed at t = 30 first.
    /// A ping is sent every 250 ms with RTTs of 20, 30 and 40 ms, so W = 9 and each odd hit charges 3. Target k
    /// starts at round tick 41k, and the round runs to completion once a hit at t = 40 would be after the end.
    /// </summary>
    public static RankedRoundRecord CompletedWithCharges() => Completed(hitTick: 40, missTick: 30);

    /// <summary>
    /// <see cref="CompletedWithCharges"/> with the hit at t = 600 and the miss at t = 500, so the round has 12
    /// targets rather than 176: still charges, misses and a completed end, in a golden fixture small enough to review.
    /// </summary>
    public static RankedRoundRecord SparseCompletedWithCharges() => Completed(hitTick: 600, missTick: 500);

    internal static RankedRoundRecord Completed(int hitTick, int missTick, string protection = "none")
    {
        var h = RoundHarness.Running(protection);
        var pings = new PingFeed(h.Round);
        int k = 0;
        int roundTick = 0;
        while (roundTick + hitTick < Rules.DurationTicks)
        {
            int age = k % 2 == 0 ? 6 : 12;
            if (k % 5 == 0)
            {
                pings.NoteUntil(h.TimeAtClock(k, missTick + age));
                h.ShotAt(k, missTick, age, dx: MissDx);
            }

            pings.NoteUntil(h.TimeAtClock(k, hitTick + age));
            roundTick = h.ShotAt(k, hitTick, age).OfType<TargetSpawnedEvent>().Single().RoundTick;
            k++;
        }

        int endClock = PastTheEnd(roundTick);
        pings.NoteUntil(h.TimeAtClock(k, endClock));
        h.AdvanceToClock(k, endClock);
        return h.Round.Record;
    }

    public static RankedRoundRecord AbortedInCountdown()
    {
        var h = new RoundHarness();
        h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs + 1_000_000);
        return h.Round.Record;
    }

    public static RankedRoundRecord AbortedMidRound()
    {
        var h = RoundHarness.Running();
        for (int k = 0; k < 3; k++)
        {
            h.ShotAt(k, 40, 6);
        }

        h.Round.Abort(RankedAbortReason.ConnectionLost, h.NowUs);
        return h.Round.Record;
    }

    /// <summary>
    /// One shot rejected for each ranked reason before the simulation, then the round runs to completion. Only shots
    /// checked for this round consume their sequence: the notRunning and wrongRound shots' 5 and 9 are not consumed,
    /// so the stale shot's 0 passes the sequence check, and the stale shot consumes it.
    /// </summary>
    public static RankedRoundRecord WithRejections()
    {
        var h = new RoundHarness();
        int centreX = (ArenaConstants.Width / 2) * ArenaConstants.SubunitsPerUnit;
        int centreY = (ArenaConstants.Height / 2) * ArenaConstants.SubunitsPerUnit;
        h.Round.Shot(RoundHarness.StartUs + 1_000_000, new RankedShotClaim(h.Round.RoundId, 5, 0, 0, centreX, centreY));   // notRunning
        h.AdvanceToClock(0, 0);

        h.ShotAt(0, 30, 6, roundId: 7, sequence: 9);   // wrongRound
        h.ShotAt(1, 60, 6);                            // stale, with sequence 0
        h.ShotAt(0, 70, 6, sequence: 0);               // sequenceNotIncreasing
        h.ShotAt(0, 80, 0);                            // future
        h.ShotAt(0, 90, 61);                           // late
        int roundTick = h.ShotAt(0, 160, 12)           // a hit charged 12 - 8 = 4
            .OfType<TargetSpawnedEvent>().Single().RoundTick;
        h.ShotAt(1, 2, 6);                             // notShown: target 1 starts at tick 4
        h.ShotAt(1, Rules.DurationTicks - roundTick, 6); // afterEnd on a valid target tick

        h.AdvanceToClock(1, PastTheEnd(roundTick));
        return h.Round.Record;
    }

    /// <summary>A server clock past the end wait of a target that starts at roundTick, whatever the RTT.</summary>
    private static int PastTheEnd(int roundTick) => Rules.DurationTicks - roundTick + TimingRules.V1.MaxAgeTicks;

    /// <summary>Pings sent every 250 ms from the round's start, noted when their replies arrive.</summary>
    private sealed class PingFeed
    {
        private const long IntervalUs = 250_000;
        private static readonly int[] RttsMs = { 20, 30, 40 };

        private readonly RankedRound _round;
        private int _next;

        public PingFeed(RankedRound round) => _round = round;

        public void NoteUntil(long nowUs)
        {
            while (true)
            {
                long sentUs = RoundHarness.StartUs + (_next * IntervalUs);
                long receivedUs = sentUs + (RttsMs[_next % RttsMs.Length] * 1_000L);
                if (receivedUs > nowUs)
                {
                    return;
                }

                _round.NotePing(new PingSample(sentUs, receivedUs));
                _next++;
            }
        }
    }
}
