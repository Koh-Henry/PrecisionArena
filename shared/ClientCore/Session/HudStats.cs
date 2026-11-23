using System;
using System.Globalization;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Display-only live figures from a snapshot. Uses the Simulation formulas; the authoritative values are in <see cref="SessionResultDto"/>.</summary>
public readonly record struct HudStats(int Score, int AccuracyBasisPoints, int? CountdownSeconds, int RemainingTicks, double RemainingFraction)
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
        double fraction = countdown is not null || rules.DurationTicks <= 0 ? 1.0 : Math.Clamp(remaining / (double)rules.DurationTicks, 0.0, 1.0);
        return new HudStats(score, accuracy, countdown, remaining, fraction);
    }
}

/// <summary>The six column texts of one history row; <see cref="Aborted"/> lets the screen style the result.</summary>
public readonly record struct HistoryRowText(string When, string Mode, string Result, string Score, string Accuracy, string HitsMisses, bool Aborted);

public static class DisplayFormat
{
    public static string Accuracy(int basisPoints) =>
        string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100}.{basisPoints % 100:00}%");

    /// <summary>A score with thousands separators, e.g. "2,400".</summary>
    public static string Score(int score) => score.ToString("N0", CultureInfo.InvariantCulture);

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

    /// <summary>The mode name, or "Moving · r=40, 1.50 s" (Chaos: "Chaos · r=40, until hit") for custom practice.</summary>
    public static string Configuration(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        PracticeModes.TryParseHistoryName(summary.Mode, out PracticeMode practice);
        return Describe(practice, summary.RulesetId == PayloadLimits.CustomPracticeRulesetId, summary.TargetRadius, summary.LifetimeTicks);
    }

    /// <summary>The same text for a start request, as the practice strip shows it.</summary>
    public static string Configuration(SessionStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        PublicRulesetDto rules = RulesetCatalog.Describe(request) ?? throw new ArgumentException("The request is not valid.", nameof(request));
        PracticeMode practice = PracticeModes.FromTargetMode((TargetMode)rules.Mode);
        return Describe(practice, request.RulesetId == PayloadLimits.CustomPracticeRulesetId, rules.TargetRadius, rules.LifetimeTicks);
    }

    private static string Describe(PracticeMode practice, bool custom, int radius, int lifetimeTicks)
    {
        string mode = PracticeModes.ShortName(practice);
        if (!custom)
        {
            return mode;
        }

        string lifetime = practice == PracticeMode.Chaos
            ? "until hit"
            : string.Create(CultureInfo.InvariantCulture, $"{Seconds(lifetimeTicks, RulesetCatalog.TickRateFor(practice))} s");
        return string.Create(CultureInfo.InvariantCulture, $"{mode} · r={radius}, {lifetime}");
    }

    /// <summary>One history row, with the recording time shown in <paramref name="zone"/>.</summary>
    public static string HistoryLine(PracticeSummary summary, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset at = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(summary.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), zone);
        string outcome = summary.Terminal == PracticeSummary.Completed ? "completed" : "aborted: " + AbortReason(summary.AbortReason, summary.AbortDetail);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{at:yyyy-MM-dd HH:mm}  {Configuration(summary)}  {outcome}  Score {summary.Score}  {Accuracy(summary.AccuracyBasisPoints)}  {summary.Hits}/{summary.Misses}");
    }

    /// <summary>One history table row as six column texts, with the recording time shown in <paramref name="zone"/>.</summary>
    public static HistoryRowText HistoryRow(PracticeSummary summary, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset at = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(summary.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), zone);
        bool aborted = summary.Terminal != PracticeSummary.Completed;
        return new HistoryRowText(
            at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            Configuration(summary),
            aborted ? "Aborted: " + AbortReason(summary.AbortReason, summary.AbortDetail) : "Completed",
            Score(summary.Score),
            Accuracy(summary.AccuracyBasisPoints),
            string.Create(CultureInfo.InvariantCulture, $"{summary.Hits} / {summary.Misses}"),
            aborted);
    }

    /// <summary>Results-screen line: saved state, personal best and any save message.</summary>
    public static string RecordLine(RecordOutcome? record)
    {
        if (record is null)
        {
            return "Not recorded";
        }

        string best = record.NewPersonalBest
            ? record.PreviousBest is { } previous ? string.Create(CultureInfo.InvariantCulture, $"New personal best (previous {previous.Score})") : "New personal best"
            : record.PreviousBest is { } current ? string.Create(CultureInfo.InvariantCulture, $"Personal best {current.Score}") : string.Empty;
        var parts = new[] { record.Saved ? "Saved" : string.Empty, best, record.Message ?? string.Empty };
        return string.Join("  ·  ", Array.FindAll(parts, p => p.Length > 0));
    }
}
