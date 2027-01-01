using System;
using System.Collections.Generic;
using System.Globalization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Player settings. Radius and lifetime other than the defaults make a custom-practice configuration with its own bests.</summary>
public sealed record PracticeSettings(
    PracticeMode DefaultMode,
    int TargetRadius,
    int LifetimeTicks,
    bool Fullscreen,
    int MasterVolumePercent,
    bool SaveReplays,
    int SensitivityHundredths,
    string CursorLook,
    int CursorSize,
    bool CursorTrail)
{
    public const int LifetimeStepTicks = 6;
    public const int MinSensitivityHundredths = 10;
    public const int MaxSensitivityHundredths = 500;
    public const int DefaultSensitivityHundredths = 100;
    public const int MinCursorSize = 16;
    public const int MaxCursorSize = 96;
    public const int CursorSizeStep = 4;
    public const int DefaultCursorSize = 40;
    public const string DefaultCursorLook = "ring";

    public static PracticeSettings Defaults { get; } =
        new(PracticeMode.Static, PracticeRequests.DefaultRadius, PracticeRequests.DefaultLifetimeTicks, false, 80, false,
            DefaultSensitivityHundredths, DefaultCursorLook, DefaultCursorSize, false);

    /// <summary>A valid copy, plus the names of the fields that were out of range and reset to their defaults.</summary>
    public (PracticeSettings Settings, IReadOnlyList<string> Reset) Normalize(IReadOnlySet<string> knownCursorLooks)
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

        if (SensitivityHundredths is < MinSensitivityHundredths or > MaxSensitivityHundredths)
        {
            s = s with { SensitivityHundredths = DefaultSensitivityHundredths };
            reset.Add(nameof(SensitivityHundredths));
        }

        if (CursorLook is null || !knownCursorLooks.Contains(CursorLook))
        {
            s = s with { CursorLook = DefaultCursorLook };
            reset.Add(nameof(CursorLook));
        }

        if (CursorSize is < MinCursorSize or > MaxCursorSize || (CursorSize - MinCursorSize) % CursorSizeStep != 0)
        {
            s = s with { CursorSize = DefaultCursorSize };
            reset.Add(nameof(CursorSize));
        }

        return (s, reset);
    }

    public double Sensitivity => SensitivityHundredths / 100.0;

    /// <summary>Clamps a typed sensitivity and rounds decimal midpoints away from zero. Invalid or non-finite input returns null.</summary>
    public static int? ParseSensitivity(string text)
    {
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
        {
            value = Math.Clamp(value, MinSensitivityHundredths / 100m, MaxSensitivityHundredths / 100m);
            return (int)Math.Round(value * 100m, MidpointRounding.AwayFromZero);
        }

        // Keep clamping finite inputs beyond decimal's range, such as 1e300.
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double large) && double.IsFinite(large)
            ? (large > 0 ? MaxSensitivityHundredths : MinSensitivityHundredths)
            : null;
    }

    public static string FormatSensitivity(int hundredths) => (hundredths / 100.0).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The menu line for a custom configuration of this mode, or null when the mode runs its preset rules.</summary>
    public string? CustomLabel(PracticeMode mode)
    {
        bool chaos = mode == PracticeMode.Chaos;
        bool radiusCustom = TargetRadius != PracticeRequests.DefaultRadius;
        bool lifetimeCustom = !chaos && LifetimeTicks != PracticeRequests.DefaultLifetimeTicks;
        if (!radiusCustom && !lifetimeCustom)
        {
            return null;
        }

        string tail = chaos ? "until hit" : $"lifetime {DisplayFormat.Seconds(LifetimeTicks, RulesetCatalog.TickRateFor(mode))} s";
        return $"Custom practice: radius {TargetRadius}, {tail}";
    }

    public SessionStartRequest ToStartRequest(PracticeMode mode) => PracticeRequests.For(mode, TargetRadius, LifetimeTicks);
}
