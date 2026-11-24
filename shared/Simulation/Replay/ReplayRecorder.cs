using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

public static class ReplayRecorder
{
    /// <summary>Snapshots a finished round. Pass seed = null for an event-based replay.</summary>
    public static ReplayRecord From(RoundSimulation sim, Ruleset rules, ulong? seed)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(rules);
        if (sim.State == RoundState.Running)
        {
            throw new InvalidOperationException("Only a finished round can be recorded.");
        }

        RoundResult result = sim.Result;
        var targets = new List<ReplayTarget>(sim.TargetEvents.Count);
        foreach (var t in sim.TargetEvents)
        {
            targets.Add(new ReplayTarget(
                t.Id, t.SpawnTick, t.Cx, t.Cy, t.Dir, rules.Mode == TargetMode.Chaos ? t.MotionSeed : null));
        }

        var shots = new List<ReplayShot>(sim.Decisions.Count);
        foreach (var d in sim.Decisions)
        {
            shots.Add(new ReplayShot(d.Sequence, d.Tick, d.X, d.Y, d.Status, d.Reason, d.TargetId));
        }

        return new ReplayRecord(
            SimulationVersions.ReplaySchemaFor(rules.Mode),
            SimulationVersions.RulesetVersion,
            SimulationVersions.SimulationVersion,
            SimulationVersions.GeneratorVersion,
            SimulationVersions.ArithmeticVersion,
            RulesetHash.Compute(rules),
            rules,
            seed,
            targets,
            shots,
            new ReplayTerminal(result.Terminal, result.AbortReason, result.TerminalTick),
            new ReplayResult(
                result.Hits,
                result.Misses,
                result.Expired,
                result.Rejected,
                result.Score,
                result.AccuracyBasisPoints,
                result.MedianAcquisitionTicks,
                result.MeanAcquisitionTicksX1000));
    }
}
