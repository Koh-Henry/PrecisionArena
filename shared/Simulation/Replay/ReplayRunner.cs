using System;
using System.Collections.Generic;
using System.Globalization;

namespace PrecisionArena.Simulation;

public static class ReplayRunner
{
    /// <summary>
    /// Re-simulates a replay and reports every difference. Unsupported versions throw
    /// UnsupportedReplayException and structural problems throw InvalidReplayException.
    /// </summary>
    public static ReplayReport Run(ReplayRecord r)
    {
        ArgumentNullException.ThrowIfNull(r);
        CheckVersions(r);
        ReplayValidator.Validate(r);

        var mismatches = new List<string>();
        Ruleset rules = r.Ruleset;

        string computedHash = RulesetHash.Compute(rules);
        if (r.RulesetHash != computedHash)
        {
            mismatches.Add($"rulesetHash: does not match the ruleset (expected {computedHash})");
        }

        ITargetSource source = r.Seed is { } seed
            ? new PracticeTargetSource(seed, rules)
            : new ReplayTargetSource(ToSpawns(r.Targets));
        var sim = new RoundSimulation(rules, source);

        try
        {
            SubmitShots(sim, r, mismatches);
            ApplyTerminal(sim, r.Terminal, rules.DurationTicks);
        }
        catch (InvalidOperationException) when (source is ReplayTargetSource)
        {
            mismatches.Add($"targets: source exhausted at id {sim.TargetEvents.Count}");
            return new ReplayReport(mismatches);
        }

        CompareTerminal(r.Terminal, sim.Result, mismatches);
        CompareTargets(r.Targets, sim.TargetEvents, mismatches);
        CompareShots(r.Shots, sim.Decisions, mismatches);
        CompareResult(r.Result, sim.Result, mismatches);
        return new ReplayReport(mismatches);
    }

    private static void CheckVersions(ReplayRecord r)
    {
        if (r.ReplaySchemaVersion is < 1 or > SimulationVersions.ReplaySchemaVersion)
        {
            throw new UnsupportedReplayException(
                $"replaySchemaVersion: found {r.ReplaySchemaVersion}, supported 1-{SimulationVersions.ReplaySchemaVersion}");
        }

        CheckVersion("rulesetVersion", r.RulesetVersion, SimulationVersions.RulesetVersion);
        CheckVersion("simulationVersion", r.SimulationVersion, SimulationVersions.SimulationVersion);
        CheckVersion("generatorVersion", r.GeneratorVersion, SimulationVersions.GeneratorVersion);
        CheckVersion("arithmeticVersion", r.ArithmeticVersion, SimulationVersions.ArithmeticVersion);
    }

    private static void CheckVersion(string field, int found, int supported)
    {
        if (found != supported)
        {
            throw new UnsupportedReplayException($"{field}: found {found}, supported {supported}");
        }
    }

    private static List<TargetSpawn> ToSpawns(IReadOnlyList<ReplayTarget> targets)
    {
        var spawns = new List<TargetSpawn>(targets.Count);
        foreach (ReplayTarget t in targets)
        {
            spawns.Add(new TargetSpawn(t.Id, t.SpawnTick, t.Cx, t.Cy, t.Dir, t.MotionSeed ?? 0));
        }

        return spawns;
    }

    private static void SubmitShots(RoundSimulation sim, ReplayRecord r, List<string> mismatches)
    {
        for (int i = 0; i < r.Shots.Count; i++)
        {
            if (sim.State != RoundState.Running)
            {
                mismatches.Add($"shots[{i}]: round ended early");
                return;
            }

            ReplayShot s = r.Shots[i];
            sim.Submit(new AcceptedShot(s.Sequence, s.Tick, s.X, s.Y));
        }
    }

    private static void ApplyTerminal(RoundSimulation sim, ReplayTerminal terminal, int durationTicks)
    {
        if (sim.State != RoundState.Running)
        {
            return;
        }

        if (terminal.State == RoundState.Completed)
        {
            sim.AdvanceTo(durationTicks);
            return;
        }

        if (terminal.Tick >= sim.CurrentTick)
        {
            sim.AdvanceTo(terminal.Tick);
        }

        sim.Abort(terminal.AbortReason!.Value);
    }

    private static void CompareTerminal(ReplayTerminal expected, RoundResult actual, List<string> mismatches)
    {
        Check(mismatches, "terminal.state", expected.State, actual.Terminal);
        Check(mismatches, "terminal.abortReason", expected.AbortReason, actual.AbortReason);
        Check(mismatches, "terminal.tick", expected.Tick, actual.TerminalTick);
    }

    private static void CompareTargets(
        IReadOnlyList<ReplayTarget> expected, IReadOnlyList<TargetSpawn> actual, List<string> mismatches)
    {
        Check(mismatches, "targets.count", expected.Count, actual.Count);
        int common = Math.Min(expected.Count, actual.Count);
        for (int i = 0; i < common; i++)
        {
            string p = $"targets[{i}]";
            Check(mismatches, $"{p}.id", expected[i].Id, actual[i].Id);
            Check(mismatches, $"{p}.spawnTick", expected[i].SpawnTick, actual[i].SpawnTick);
            Check(mismatches, $"{p}.cx", expected[i].Cx, actual[i].Cx);
            Check(mismatches, $"{p}.cy", expected[i].Cy, actual[i].Cy);
            Check(mismatches, $"{p}.dir", expected[i].Dir, actual[i].Dir);
            Check(mismatches, $"{p}.motionSeed", expected[i].MotionSeed ?? 0, actual[i].MotionSeed);
        }
    }

    private static void CompareShots(
        IReadOnlyList<ReplayShot> expected, IReadOnlyList<ShotDecision> actual, List<string> mismatches)
    {
        Check(mismatches, "shots.count", expected.Count, actual.Count);
        int common = Math.Min(expected.Count, actual.Count);
        for (int i = 0; i < common; i++)
        {
            string p = $"shots[{i}]";
            Check(mismatches, $"{p}.sequence", expected[i].Sequence, actual[i].Sequence);
            Check(mismatches, $"{p}.tick", expected[i].Tick, actual[i].Tick);
            Check(mismatches, $"{p}.x", expected[i].X, actual[i].X);
            Check(mismatches, $"{p}.y", expected[i].Y, actual[i].Y);
            Check(mismatches, $"{p}.status", expected[i].Status, actual[i].Status);
            Check(mismatches, $"{p}.reason", expected[i].Reason, actual[i].Reason);
            Check(mismatches, $"{p}.targetId", expected[i].TargetId, actual[i].TargetId);
        }
    }

    private static void CompareResult(ReplayResult expected, RoundResult actual, List<string> mismatches)
    {
        Check(mismatches, "result.hits", expected.Hits, actual.Hits);
        Check(mismatches, "result.misses", expected.Misses, actual.Misses);
        Check(mismatches, "result.expired", expected.Expired, actual.Expired);
        Check(mismatches, "result.rejected", expected.Rejected, actual.Rejected);
        Check(mismatches, "result.score", expected.Score, actual.Score);
        Check(mismatches, "result.accuracyBasisPoints", expected.AccuracyBasisPoints, actual.AccuracyBasisPoints);
        Check(mismatches, "result.medianAcquisitionTicks", expected.MedianAcquisitionTicks, actual.MedianAcquisitionTicks);
        Check(
            mismatches,
            "result.meanAcquisitionTicksX1000",
            expected.MeanAcquisitionTicksX1000,
            actual.MeanAcquisitionTicksX1000);
    }

    private static void Check<T>(List<string> mismatches, string name, T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            mismatches.Add($"{name}: expected {Format(expected)}, got {Format(actual)}");
        }
    }

    private static string Format<T>(T value) => value switch
    {
        null => "null",
        Enum e => char.ToLowerInvariant(e.ToString()[0]) + e.ToString()[1..],
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };
}
