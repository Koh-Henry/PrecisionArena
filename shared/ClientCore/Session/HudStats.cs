using System;
using System.Globalization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Display-only live figures from a snapshot. Uses the Simulation formulas; the authoritative values are in <see cref="SessionResultDto"/>.</summary>
public readonly record struct HudStats(int Score, int AccuracyBasisPoints, int? CountdownSeconds, int RemainingTicks)
{
    public static HudStats From(SessionSnapshot snapshot, PublicRulesetDto rules)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        int attempts = snapshot.Hits + snapshot.Misses;
        int accuracy = attempts == 0 ? 0 : (int)((long)snapshot.Hits * 10_000 / attempts);
        int score = (int)Math.Min(100L * snapshot.Hits, int.MaxValue);
        int? countdown = snapshot.State == SessionStates.Countdown && snapshot.Tick < 0
            ? (int)((-(long)snapshot.Tick + rules.TickRate - 1) / rules.TickRate)
            : null;
        int remaining = Math.Clamp(rules.DurationTicks - Math.Max(snapshot.Tick, 0), 0, rules.DurationTicks);
        return new HudStats(score, accuracy, countdown, remaining);
    }
}

public static class DisplayFormat
{
    public static string Accuracy(int basisPoints) =>
        string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100}.{basisPoints % 100:00}%");

    public static string Seconds(int ticks, int tickRate) =>
        (ticks / (double)tickRate).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Milliseconds(int? ticks, int tickRate) =>
        ticks is { } t ? string.Create(CultureInfo.InvariantCulture, $"{(long)t * 1000 / tickRate} ms") : "—";

    public static string MeanMilliseconds(long? ticksX1000, int tickRate) =>
        ticksX1000 is { } t ? string.Create(CultureInfo.InvariantCulture, $"{t / tickRate} ms") : "—";

    /// <summary>Human text for a camelCase <see cref="SessionResultDto.AbortReason"/>, refined by an abort detail code when present.</summary>
    public static string AbortReason(string? reason, string? detail = null) => (detail ?? reason) switch
    {
        null => "completed",
        SessionErrorCodes.DisplayChanged => "the window changed size",
        "restart" => "restarted",
        "menu" => "left for the menu",
        "focusLoss" => "focus lost",
        "timingDiscontinuity" => "the game stalled for more than 250 ms",
        "queueOverflow" => "too many clicks were queued",
        _ => "an internal error",
    };
}
