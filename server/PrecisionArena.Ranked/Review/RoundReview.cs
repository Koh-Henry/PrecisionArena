using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>What review measured in one round. The percentages are null when the round has no hits.</summary>
public sealed record ReviewReport(
    int Hits,
    int FastHits,
    double? TimingSpreadPercent,
    double? CenterOffsetPercent,
    IReadOnlyList<string> Flags);

/// <summary>Measures a round that passed its audit. A flag is a reason to look at a round, never proof of cheating.</summary>
public static class RoundReview
{
    public static ReviewReport Measure(RankedRoundRecord record, ReviewLimits limits)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(limits);
        ReplayRecord replay = record.Replay;
        var visible = new List<int>();
        var offsets = new List<double>();
        foreach (ReplayShot shot in replay.Shots)
        {
            if (shot.Status != ShotStatus.Hit || shot.TargetId is not { } id)
            {
                continue;
            }

            ReplayTarget target = replay.Targets[id];
            int life = shot.Tick - target.SpawnTick;
            // A late shot starts the next target partway through its life. The player never saw those ticks.
            visible.Add(life - record.Envelope.Targets[id].StartTick);
            offsets.Add(OffsetPercent(target, replay.Ruleset, life, shot));
        }

        int fast = visible.Count(ticks => ticks * 1000L < (long)limits.FastHitMs * replay.Ruleset.TickRate);
        var flags = new List<string>();
        if (fast >= limits.MinFastHits)
        {
            flags.Add("fastHits");
        }

        if (visible.Count == 0)
        {
            return new ReviewReport(0, 0, null, null, flags);
        }

        double spread = SpreadPercent(visible);
        offsets.Sort();
        double offset = offsets[(offsets.Count - 1) / 2];
        if (visible.Count >= limits.MinHits)
        {
            if (spread < limits.MaxTimingSpreadPercent)
            {
                flags.Add("evenTiming");
            }

            if (offset < limits.MaxCenterOffsetPercent)
            {
                flags.Add("centeredHits");
            }
        }

        return new ReviewReport(visible.Count, fast, spread, offset, flags);
    }

    private static double SpreadPercent(List<int> ticks)
    {
        double mean = ticks.Average();
        return mean == 0 ? 0 : 100 * Math.Sqrt(ticks.Average(t => (t - mean) * (t - mean))) / mean;
    }

    /// <summary>The shot's distance from the target's centre at that tick, as a share of the radius.</summary>
    private static double OffsetPercent(ReplayTarget target, Ruleset rules, int life, ReplayShot shot)
    {
        var motion = new ChaosMotion(
            new TargetSpawn(target.Id, target.SpawnTick, target.Cx, target.Cy, target.Dir, target.MotionSeed ?? 0), rules);
        for (int i = 0; i < life; i++)
        {
            motion.Step();
        }

        double dx = shot.X - motion.Center.X;
        double dy = shot.Y - motion.Center.Y;
        return 100 * Math.Sqrt((dx * dx) + (dy * dy)) / (rules.TargetRadius * ArenaConstants.SubunitsPerUnit);
    }
}
