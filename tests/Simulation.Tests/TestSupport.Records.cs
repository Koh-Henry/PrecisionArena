using PrecisionArena.Simulation;

namespace PrecisionArena.Simulation.Tests;

internal static partial class TestSupport
{
    /// <summary>
    /// Seed 7, static rules: hit @10 (seq 0), miss @20 (seq 1), SequenceNotIncreasing @30,
    /// OutOfBounds @40 (seq 2), then completed. Two rejected decisions are recorded.
    /// </summary>
    public static ReplayRecord SampleRecord(ulong? seed = 7)
    {
        Ruleset rules = Ruleset.StaticClickV1;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(7, rules));
        sim.AdvanceTo(10);
        TargetSpawn target = sim.ActiveTarget!.Value;
        sim.Submit(new AcceptedShot(0, 10, sim.CenterXOf(target, 10), target.Cy));
        sim.Submit(MissShot(1, 20));
        sim.Submit(MissShot(1, 30));
        sim.Submit(new AcceptedShot(2, 40, -1, MissY));
        sim.AdvanceTo(rules.DurationTicks);
        return ReplayRecorder.From(sim, rules, seed);
    }

    /// <summary>Seed 3, MovingAny or Chaos rules: one hit @10 aimed at the active centre, then completed.</summary>
    public static ReplayRecord NewModeRecord(Ruleset rules)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(3, rules));
        sim.AdvanceTo(10);
        LogicalPoint c = sim.ActiveCenter!.Value;
        sim.Submit(new AcceptedShot(0, 10, c.X, c.Y));
        sim.AdvanceTo(rules.DurationTicks);
        return ReplayRecorder.From(sim, rules, 3UL);
    }

    /// <summary>Seed 5, static rules: one hit @10, aborted by Restart at tick 500.</summary>
    public static ReplayRecord AbortedRecord()
    {
        Ruleset rules = Ruleset.StaticClickV1;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(5, rules));
        sim.AdvanceTo(10);
        TargetSpawn target = sim.ActiveTarget!.Value;
        sim.Submit(new AcceptedShot(0, 10, sim.CenterXOf(target, 10), target.Cy));
        sim.AdvanceTo(500);
        sim.Abort(AbortReason.Restart);
        return ReplayRecorder.From(sim, rules, 5UL);
    }
}
