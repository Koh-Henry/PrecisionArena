using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

public static class ReplayValidator
{
    private const int ExtraShotAllowance = 1024;

    /// <summary>Structural checks that run before any simulation. Throws InvalidReplayException with path and reason.</summary>
    public static void Validate(ReplayRecord r)
    {
        System.ArgumentNullException.ThrowIfNull(r);
        ValidateNoNullEntries(r);

        IReadOnlyList<string> rulesetErrors = RulesetValidator.Validate(r.Ruleset);
        if (rulesetErrors.Count > 0)
        {
            throw Fail("ruleset", string.Join("; ", rulesetErrors));
        }

        int expectedSchema = SimulationVersions.ReplaySchemaFor(r.Ruleset.Mode);
        if (r.ReplaySchemaVersion != expectedSchema)
        {
            throw Fail(
                "replaySchemaVersion",
                $"{r.ReplaySchemaVersion} does not match schema {expectedSchema}, which {r.Ruleset.Mode} replays use");
        }

        int duration = r.Ruleset.DurationTicks;
        ValidateTargets(r, duration);
        ValidateShots(r, duration);
        ValidateTerminal(r.Terminal, duration);

        if (r.Seed is null && r.Targets.Count < 1)
        {
            throw Fail("targets", "an event-based replay (seed is null) needs at least one target");
        }
    }

    // Must run first: RespectNullableAnnotations does not check collection elements, so a null entry survives deserialization.
    private static void ValidateNoNullEntries(ReplayRecord r)
    {
        for (int i = 0; i < r.Targets.Count; i++)
        {
            if (r.Targets[i] is null)
            {
                throw Fail($"targets[{i}]", "null entry");
            }
        }

        for (int i = 0; i < r.Shots.Count; i++)
        {
            if (r.Shots[i] is null)
            {
                throw Fail($"shots[{i}]", "null entry");
            }
        }
    }

    private static void ValidateTargets(ReplayRecord r, int duration)
    {
        if (r.Targets.Count > duration + 1)
        {
            throw Fail("targets.count", $"{r.Targets.Count} exceeds the limit of {duration + 1}");
        }

        var bounds = TargetBounds.For(r.Ruleset.TargetRadius);
        for (int i = 0; i < r.Targets.Count; i++)
        {
            ReplayTarget t = r.Targets[i];
            string p = $"targets[{i}]";
            if (t.Id != i)
            {
                throw Fail($"{p}.id", $"expected {i}, found {t.Id}");
            }

            if (t.SpawnTick < 0 || t.SpawnTick >= duration)
            {
                throw Fail($"{p}.spawnTick", $"{t.SpawnTick} is outside [0, {duration})");
            }

            if (t.Cx < bounds.MinCx || t.Cx > bounds.MaxCx)
            {
                throw Fail($"{p}.cx", $"{t.Cx} is outside [{bounds.MinCx}, {bounds.MaxCx}]");
            }

            if (t.Cy < bounds.MinCy || t.Cy > bounds.MaxCy)
            {
                throw Fail($"{p}.cy", $"{t.Cy} is outside [{bounds.MinCy}, {bounds.MaxCy}]");
            }

            ValidateDirAndSeed(r.Ruleset.Mode, t, p);
        }
    }

    private static void ValidateDirAndSeed(TargetMode mode, ReplayTarget t, string p)
    {
        switch (mode)
        {
            case TargetMode.MovingAny:
                if (t.Dir < 0 || t.Dir >= Directions.Count)
                {
                    throw Fail($"{p}.dir", $"{t.Dir} is not a heading in [0, {Directions.Count})");
                }

                break;
            case TargetMode.Chaos:
                if (t.Dir != 0)
                {
                    throw Fail($"{p}.dir", "must be 0 for chaos");
                }

                if (t.MotionSeed is null)
                {
                    throw Fail($"{p}.motionSeed", "required for chaos");
                }

                break;
            default:
                if (t.Dir != -1 && t.Dir != 1)
                {
                    throw Fail($"{p}.dir", $"{t.Dir} is not -1 or +1");
                }

                break;
        }

        if (mode != TargetMode.Chaos && t.MotionSeed is not null)
        {
            throw Fail($"{p}.motionSeed", "only chaos targets have one");
        }
    }

    private static void ValidateShots(ReplayRecord r, int duration)
    {
        int limit = duration + ExtraShotAllowance;
        if (r.Shots.Count > limit)
        {
            throw Fail("shots.count", $"{r.Shots.Count} exceeds the limit of {limit}");
        }

        for (int i = 0; i < r.Shots.Count; i++)
        {
            ReplayShot shot = r.Shots[i];
            if (shot.Tick < 0)
            {
                throw Fail($"shots[{i}].tick", $"{shot.Tick} is negative");
            }

            if (!Enum.IsDefined(shot.Status))
            {
                throw Fail($"shots[{i}].status", $"{(int)shot.Status} is not a defined ShotStatus");
            }

            if (shot.Reason is { } reason && !Enum.IsDefined(reason))
            {
                throw Fail($"shots[{i}].reason", $"{(int)reason} is not a defined RejectReason");
            }
        }
    }

    private static void ValidateTerminal(ReplayTerminal t, int duration)
    {
        if (!Enum.IsDefined(t.State))
        {
            throw Fail("terminal.state", $"{(int)t.State} is not a defined RoundState");
        }

        if (t.AbortReason is { } abortReason && !Enum.IsDefined(abortReason))
        {
            throw Fail("terminal.abortReason", $"{(int)abortReason} is not a defined AbortReason");
        }

        switch (t.State)
        {
            case RoundState.Completed:
                if (t.AbortReason is not null)
                {
                    throw Fail("terminal.abortReason", "must be null when the round completed");
                }

                if (t.Tick != duration)
                {
                    throw Fail("terminal.tick", $"{t.Tick} must equal durationTicks {duration} when completed");
                }

                break;
            case RoundState.Aborted:
                if (t.AbortReason is null)
                {
                    throw Fail("terminal.abortReason", "is required when the round aborted");
                }

                if (t.Tick < 0 || t.Tick >= duration)
                {
                    throw Fail("terminal.tick", $"{t.Tick} is outside [0, {duration}) when aborted");
                }

                break;
            default:
                throw Fail("terminal.state", $"{t.State} is not a valid terminal state");
        }
    }

    private static InvalidReplayException Fail(string path, string reason) => new($"{path}: {reason}");
}
