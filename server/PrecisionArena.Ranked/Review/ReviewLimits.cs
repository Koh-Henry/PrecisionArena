namespace PrecisionArena.Ranked;

/// <summary>When a round is unusual enough to flag. The defaults are uncalibrated guesses.</summary>
public sealed record ReviewLimits
{
    public int FastHitMs { get; init; } = 100;

    public int MinFastHits { get; init; } = 3;

    /// <summary>The hits a round needs before its timing or aim can be flagged.</summary>
    public int MinHits { get; init; } = 10;

    public double MaxTimingSpreadPercent { get; init; } = 10;

    public double MaxCenterOffsetPercent { get; init; } = 10;

    /// <summary>A method, so the configuration binder doesn't accept it as a setting.</summary>
    public bool IsValid() =>
        FastHitMs is >= 1 and <= 60_000
        && MinFastHits >= 1
        && MinHits >= 1
        && MaxTimingSpreadPercent is >= 0.0 and <= 100.0
        && MaxCenterOffsetPercent is >= 0.0 and <= 100.0;
}
