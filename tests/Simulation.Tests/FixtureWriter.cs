using System;
using System.IO;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

/// <summary>Skipped unless PA_WRITE_FIXTURES=1. CI never sets the variable.</summary>
public sealed class WriteFixturesFactAttribute : FactAttribute
{
    public WriteFixturesFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PA_WRITE_FIXTURES") != "1")
        {
            Skip = "Set PA_WRITE_FIXTURES=1 to regenerate the generated golden fixtures.";
        }
    }
}

public sealed class FixtureWriter
{
    [WriteFixturesFact]
    public void Writes_the_generated_golden_fixtures()
    {
        string directory = Path.Combine(FindRepositoryRoot(), "tests", "fixtures", "golden_rounds");
        Directory.CreateDirectory(directory);

        Write(directory, "static_all_miss", StaticAllMiss());
        Write(directory, "static_mixed", Mixed(Ruleset.StaticClickV1, seed: 2, step: 50, aimEvery: 2, recordedSeed: 2));
        Write(directory, "moving_mixed", Mixed(Ruleset.MovingClickV1, seed: 3, step: 37, aimEvery: 3, recordedSeed: 3));
        Write(directory, "moving_wall_reflection", MovingWallReflection());
        Write(directory, "aborted_restart", AbortedRestart());
        Write(directory, "moving_any_mixed", Mixed(Ruleset.MovingAnyClickV1, seed: 4, step: 41, aimEvery: 3, recordedSeed: 4));
        Write(directory, "chaos_mixed", Mixed(Ruleset.ChaosClickV1, seed: 5, step: 45, aimEvery: 2, recordedSeed: 5));
        Write(directory, "event_based_static", Mixed(Ruleset.StaticClickV1, seed: 6, step: 60, aimEvery: 2, recordedSeed: null));
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory.");
    }

    private static void Write(string directory, string name, ReplayRecord record)
    {
        ReplayReport report = ReplayRunner.Run(record);
        Assert.True(report.Passed, $"{name}: {string.Join(" | ", report.Mismatches)}");
        string path = Path.Combine(directory, name + ".json");
        File.WriteAllText(path, ReplaySerializer.Serialize(record) + "\n", new UTF8Encoding(false));
    }

    /// <summary>Seed 1, static: a miss in the top-left corner every 100 ticks.</summary>
    private static ReplayRecord StaticAllMiss()
    {
        Ruleset rules = Ruleset.StaticClickV1;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(1, rules));
        for (int i = 0; i * 100 < rules.DurationTicks; i++)
        {
            sim.Submit(MissShot(i, i * 100));
        }

        sim.AdvanceTo(rules.DurationTicks);
        return ReplayRecorder.From(sim, rules, 1);
    }

    /// <summary>
    /// A shot every step ticks. Every aimEvery-th shot is aimed at the live target, the rest go to the corner.
    /// Fixed shots add each rejection reason once or more.
    /// </summary>
    private static ReplayRecord Mixed(Ruleset rules, ulong seed, int step, int aimEvery, ulong? recordedSeed)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(seed, rules));
        int sequence = 0;
        for (int i = 0; i * step < rules.DurationTicks - 1; i++)
        {
            int tick = i * step;
            if (i == 9)
            {
                // Retroactive relative to the previous shot. A replay only submits shots, so the rejection
                // must not depend on a frame-driven AdvanceTo.
                sim.Submit(new AcceptedShot(sequence++, tick - step - 1, MissX, MissY));
            }

            sim.AdvanceTo(tick);
            if (i == 5)
            {
                sim.Submit(new AcceptedShot(sequence++, tick, -1, MissY)); // OutOfBounds, slot stays free
            }

            if (i == 7)
            {
                sim.Submit(new AcceptedShot(sequence - 1, tick, MissX, MissY)); // SequenceNotIncreasing
            }

            if (i % aimEvery == 0 && sim.ActiveCenter is { } center)
            {
                sim.Submit(new AcceptedShot(sequence++, tick, center.X, center.Y));
            }
            else
            {
                sim.Submit(MissShot(sequence++, tick));
            }

            if (i == 3)
            {
                sim.Submit(MissShot(sequence++, tick)); // TickAlreadyUsed
            }
        }

        sim.AdvanceTo(rules.DurationTicks);
        return ReplayRecorder.From(sim, rules, recordedSeed);
    }

    /// <summary>Seed 4, moving: hits each target on its last live tick when it has already bounced off a wall.</summary>
    private static ReplayRecord MovingWallReflection()
    {
        Ruleset rules = Ruleset.MovingClickV1;
        var bounds = TargetBounds.For(rules.TargetRadius);
        long span = bounds.MaxCx - bounds.MinCx;
        long velocity = (long)rules.MoveSpeed * ArenaConstants.SubunitsPerUnit / rules.TickRate;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(4, rules));
        int sequence = 0;
        for (int tick = 0; tick < rules.DurationTicks; tick++)
        {
            sim.AdvanceTo(tick);
            if (sim.ActiveTarget is not { } t || tick != t.SpawnTick + rules.LifetimeTicks - 1)
            {
                continue;
            }

            long unfolded = t.Cx - bounds.MinCx + t.Dir * velocity * (tick - t.SpawnTick);
            if (unfolded < 0 || unfolded > span)
            {
                sim.Submit(new AcceptedShot(sequence++, tick, sim.CenterXOf(t, tick), t.Cy));
            }
        }

        sim.AdvanceTo(rules.DurationTicks);
        Assert.True(sim.Result.Hits >= 5, "the seed must produce several wall bounces");
        return ReplayRecorder.From(sim, rules, 4);
    }

    /// <summary>Seed 5, static: hit @10, miss @20, aborted by Restart at tick 500.</summary>
    private static ReplayRecord AbortedRestart()
    {
        Ruleset rules = Ruleset.StaticClickV1;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(5, rules));
        sim.AdvanceTo(10);
        TargetSpawn target = sim.ActiveTarget!.Value;
        sim.Submit(new AcceptedShot(0, 10, sim.CenterXOf(target, 10), target.Cy));
        sim.Submit(MissShot(1, 20));
        sim.AdvanceTo(500);
        sim.Abort(AbortReason.Restart);
        return ReplayRecorder.From(sim, rules, 5);
    }
}
