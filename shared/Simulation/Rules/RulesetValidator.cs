using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

public static class RulesetValidator
{
    private const int MaxDurationTicks = 3_600_000;
    private const int MaxMoveSpeed = 4096;

    /// <summary>Returns one message per violated rule; an empty list means valid. Never throws.</summary>
    public static IReadOnlyList<string> Validate(Ruleset? r)
    {
        if (r is null)
            return ["ruleset: null"];

        var errors = new List<string>();

        if (r.RulesetVersion != 1)
            errors.Add("RulesetVersion must be 1");

        if (!Enum.IsDefined(r.Mode))
            errors.Add("Mode must be a defined TargetMode");

        var tickRateValid = r.TickRate is >= 1 and <= 1000;
        if (!tickRateValid)
            errors.Add("TickRate must be in [1, 1000]");

        if (r.DurationTicks is < 1 or > MaxDurationTicks)
            errors.Add("DurationTicks must be in [1, 3600000]");

        if (r.TargetRadius is < 16 or > 64)
            errors.Add("TargetRadius must be in [16, 64]");

        if (r.LifetimeTicks < 1 || r.LifetimeTicks > r.DurationTicks)
            errors.Add("LifetimeTicks must be in [1, DurationTicks]");

        if (r.Mode == TargetMode.Static)
        {
            if (r.MoveSpeed != 0)
                errors.Add("MoveSpeed must be 0 for Static mode");
        }
        else if (r.Mode is TargetMode.Moving or TargetMode.MovingAny)
        {
            if (r.MoveSpeed is < 1 or > MaxMoveSpeed)
                errors.Add($"MoveSpeed must be in [1, 4096] for {r.Mode} mode");

            // Only divide when TickRate is already valid, so this never divides by zero.
            if (tickRateValid && (long)r.MoveSpeed * ArenaConstants.SubunitsPerUnit % r.TickRate != 0)
                errors.Add("MoveSpeed*256 must be divisible by TickRate");
        }

        else if (r.Mode == TargetMode.Chaos)
        {
            if (r.TickRate != ChaosMotion.RequiredTickRate)
                errors.Add("TickRate must be 120 for Chaos mode");

            if (r.MoveSpeed != ChaosMotion.TopSpeed)
                errors.Add("MoveSpeed must be 720 for Chaos mode");

            if (r.LifetimeTicks != r.DurationTicks)
                errors.Add("LifetimeTicks must equal DurationTicks for Chaos mode");
        }

        return errors;
    }
}
