using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Player settings. Radius and lifetime other than the defaults make a custom-practice configuration with its own bests.</summary>
public sealed record PracticeSettings(
    PracticeMode DefaultMode,
    int TargetRadius,
    int LifetimeTicks,
    bool Fullscreen,
    int MasterVolumePercent,
    bool SaveReplays)
{
    public const int LifetimeStepTicks = 6;

    public static PracticeSettings Defaults { get; } =
        new(PracticeMode.Static, PracticeRequests.DefaultRadius, PracticeRequests.DefaultLifetimeTicks, false, 80, false);

    /// <summary>A valid copy, plus the names of the fields that were out of range and reset to their defaults.</summary>
    public (PracticeSettings Settings, IReadOnlyList<string> Reset) Normalize()
    {
        var reset = new List<string>();
        PracticeSettings s = this;
        if (!Enum.IsDefined(DefaultMode))
        {
            s = s with { DefaultMode = Defaults.DefaultMode };
            reset.Add(nameof(DefaultMode));
        }

        if (TargetRadius is < RulesetCatalog.MinCustomRadius or > RulesetCatalog.MaxCustomRadius)
        {
            s = s with { TargetRadius = Defaults.TargetRadius };
            reset.Add(nameof(TargetRadius));
        }

        if (LifetimeTicks is < RulesetCatalog.MinCustomLifetimeTicks or > RulesetCatalog.MaxCustomLifetimeTicks)
        {
            s = s with { LifetimeTicks = Defaults.LifetimeTicks };
            reset.Add(nameof(LifetimeTicks));
        }

        if (MasterVolumePercent is < 0 or > 100)
        {
            s = s with { MasterVolumePercent = Defaults.MasterVolumePercent };
            reset.Add(nameof(MasterVolumePercent));
        }

        return (s, reset);
    }

    public bool IsCustom => TargetRadius != PracticeRequests.DefaultRadius || LifetimeTicks != PracticeRequests.DefaultLifetimeTicks;

    public SessionStartRequest ToStartRequest(PracticeMode mode) => PracticeRequests.For(mode, TargetRadius, LifetimeTicks);
}
