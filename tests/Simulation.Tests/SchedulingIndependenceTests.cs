using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class SchedulingIndependenceTests
{
    private const ulong Seed = 42;

    public static IEnumerable<object[]> Rulesets()
    {
        yield return new object[] { Ruleset.StaticClickV1 };
        yield return new object[] { Ruleset.MovingClickV1 };
    }

    [Theory]
    [MemberData(nameof(Rulesets))]
    public void Shot_list_is_meaningful(Ruleset rules)
    {
        (var decisions, RoundResult result, _) = Run(rules, BuildShots(rules), Array.Empty<int>());

        Assert.True(result.Hits > 20);
        Assert.True(result.Misses > 20);
        Assert.True(result.Rejected > 5);
        Assert.True(result.Expired > 0);
        Assert.Contains(decisions, d => d.Reason == RejectReason.OutOfBounds);
        Assert.Contains(decisions, d => d.Reason == RejectReason.TickAlreadyUsed);
        Assert.Contains(decisions, d => d.Reason == RejectReason.SequenceNotIncreasing);
    }

    [Theory]
    [MemberData(nameof(Rulesets))]
    public void Frame_boundaries_at_30_60_144_and_240_fps_give_identical_results(Ruleset rules)
    {
        List<AcceptedShot> shots = BuildShots(rules);
        var baseline = PerTickReference(rules, shots);
        AssertSame(baseline, Run(rules, shots, Array.Empty<int>()), "no frames");

        foreach (int fps in new[] { 30, 60, 144, 240 })
        {
            int[] frames = Enumerable.Range(0, int.MaxValue)
                .Select(k => (int)((long)k * rules.TickRate / fps))
                .TakeWhile(t => t < rules.DurationTicks)
                .ToArray();

            var actual = Run(rules, shots, frames);

            AssertSame(baseline, actual, $"{fps} fps");
        }
    }

    [Theory]
    [MemberData(nameof(Rulesets))]
    public void Random_chunking_gives_identical_results(Ruleset rules)
    {
        List<AcceptedShot> shots = BuildShots(rules);
        var baseline = PerTickReference(rules, shots);

        foreach (int chunkSeed in new[] { 1, 2, 3, 4, 5 })
        {
            AssertSame(baseline, Run(rules, shots, RandomFrames(rules, chunkSeed, 500)), $"chunk seed {chunkSeed}");
        }
    }

    [Theory]
    [MemberData(nameof(Rulesets))]
    public void Short_random_chunks_split_expiry_and_spawn_boundaries_identically(Ruleset rules)
    {
        List<AcceptedShot> shots = BuildShots(rules);
        var baseline = PerTickReference(rules, shots);

        foreach (int chunkSeed in new[] { 11, 12, 13, 14, 15, 16 })
        {
            AssertSame(baseline, Run(rules, shots, RandomFrames(rules, chunkSeed, 8)), $"short chunk seed {chunkSeed}");
        }
    }

    [Theory]
    [MemberData(nameof(Rulesets))]
    public void Per_tick_reference_matches_unframed_run(Ruleset rules)
    {
        List<AcceptedShot> shots = BuildShots(rules);

        AssertSame(PerTickReference(rules, shots), Run(rules, shots, Array.Empty<int>()), "no frames");
    }

    private static List<int> RandomFrames(Ruleset rules, int chunkSeed, int maxExclusive)
    {
        var random = new Random(chunkSeed);
        var frames = new List<int>();
        int tick = 0;
        while (tick < rules.DurationTicks)
        {
            tick += random.Next(1, maxExclusive);
            frames.Add(Math.Min(tick, rules.DurationTicks));
        }

        return frames;
    }

    /// <summary>Advances one tick at a time, submitting each shot when its tick is reached, in (tick, sequence) order.</summary>
    private static (IReadOnlyList<ShotDecision> Decisions, RoundResult Result, IReadOnlyList<TargetSpawn> Targets) PerTickReference(
        Ruleset rules, IReadOnlyList<AcceptedShot> shots)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(Seed, rules));
        var ordered = shots.OrderBy(s => s.Tick).ThenBy(s => s.Sequence).ToList();
        int next = 0;
        for (int t = 0; t <= rules.DurationTicks; t++)
        {
            sim.AdvanceTo(t);
            while (next < ordered.Count && ordered[next].Tick <= t)
            {
                sim.Submit(ordered[next++]);
            }
        }

        while (next < ordered.Count)
        {
            sim.Submit(ordered[next++]);
        }

        return (sim.Decisions, sim.Result, sim.TargetEvents);
    }

    private static void AssertSame(
        (IReadOnlyList<ShotDecision> Decisions, RoundResult Result, IReadOnlyList<TargetSpawn> Targets) expected,
        (IReadOnlyList<ShotDecision> Decisions, RoundResult Result, IReadOnlyList<TargetSpawn> Targets) actual,
        string label)
    {
        Assert.True(expected.Decisions.SequenceEqual(actual.Decisions), $"{label}: decisions differ");
        Assert.True(expected.Targets.SequenceEqual(actual.Targets), $"{label}: targets differ");
        Assert.Equal(expected.Result, actual.Result);
    }

    /// <summary>
    /// Mimics a frame loop: shots whose tick is at or before the frame are submitted first, then the
    /// simulation advances to the frame tick. An empty frame list submits every shot with no intermediate advance.
    /// </summary>
    private static (IReadOnlyList<ShotDecision> Decisions, RoundResult Result, IReadOnlyList<TargetSpawn> Targets) Run(
        Ruleset rules, IReadOnlyList<AcceptedShot> shots, IEnumerable<int> frameTicks)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(Seed, rules));
        int next = 0;
        foreach (int frame in frameTicks)
        {
            while (next < shots.Count && shots[next].Tick <= frame)
            {
                sim.Submit(shots[next++]);
            }

            sim.AdvanceTo(frame);
        }

        while (next < shots.Count)
        {
            sim.Submit(shots[next++]);
        }

        sim.AdvanceTo(rules.DurationTicks);
        return (sim.Decisions, sim.Result, sim.TargetEvents);
    }

    /// <summary>
    /// Builds a deterministic shot list by playing a reference round, so about a third of the shots
    /// are aimed at the live target. Includes out-of-bounds, same-tick and repeated-sequence shots.
    /// </summary>
    private static List<AcceptedShot> BuildShots(Ruleset rules)
    {
        var reference = new RoundSimulation(rules, new PracticeTargetSource(Seed, rules));
        var random = new Random(1234);
        var shots = new List<AcceptedShot>();
        int sequence = 0;
        int tick = 0;

        void Add(AcceptedShot shot)
        {
            shots.Add(shot);
            reference.Submit(shot);
        }

        for (int i = 0; tick < rules.DurationTicks - 1; i++)
        {
            reference.AdvanceTo(tick);
            if (i % 17 == 5)
            {
                Add(new AcceptedShot(sequence++, tick, -1, MissY));
            }
            else if (i % 3 == 0 && reference.ActiveTarget is { } target)
            {
                Add(new AcceptedShot(sequence++, tick, reference.CenterXOf(target, tick), target.Cy));
            }
            else
            {
                Add(new AcceptedShot(sequence++, tick, random.Next(0, ArenaConstants.Width * ArenaConstants.SubunitsPerUnit), random.Next(ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit, ArenaConstants.Height * ArenaConstants.SubunitsPerUnit)));
            }

            if (i % 25 == 7)
            {
                Add(new AcceptedShot(sequence++, tick, MissX, MissY));
            }

            if (i % 31 == 11)
            {
                Add(new AcceptedShot(sequence - 1, tick + 1, MissX, MissY));
            }

            tick += random.Next(1, 30);
        }

        return shots;
    }
}
