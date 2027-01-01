using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>One history entry. Editable practice data: never evidence of a verified result.</summary>
public sealed record PracticeSummary(
    long RoundId,
    string RecordedAtUtc,
    string Origin,
    string Terminal,
    string? AbortReason,
    string? AbortDetail,
    string RulesetId,
    string Mode,
    string RulesHash,
    int RulesetVersion,
    int SimulationVersion,
    string InputCategory,
    int TargetRadius,
    int LifetimeTicks,
    int Hits,
    int Misses,
    int Expired,
    int Rejected,
    int Score,
    int AccuracyBasisPoints,
    int? MedianAcquisitionTicks,
    long? MeanAcquisitionTicksX1000)
{
    public const string Completed = "completed";
    public const string Aborted = "aborted";
    public const string StaticMode = "static";
    public const string MovingMode = "moving";
    public const string MovingAnyMode = "moving_any";
    public const string ChaosMode = "chaos";

    public static PracticeSummary From(CompletedRound round, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(round);
        SessionResultDto r = round.Result;
        return new PracticeSummary(
            r.RoundId,
            recordedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            r.Origin,
            r.Terminal,
            r.AbortReason,
            round.AbortDetail,
            round.RulesetId,
            PracticeModes.HistoryName(PracticeModes.FromTargetMode(round.Rules.Mode)),
            r.RulesHash,
            r.RulesetVersion,
            r.SimulationVersion,
            round.InputCategory,
            round.Rules.TargetRadius,
            round.Rules.LifetimeTicks,
            r.Hits,
            r.Misses,
            r.Expired,
            r.Rejected,
            r.Score,
            r.AccuracyBasisPoints,
            r.MedianAcquisitionTicks,
            r.MeanAcquisitionTicksX1000);
    }
}

/// <summary>Bests are compared only within the exact configuration and input category.</summary>
public readonly record struct BestKey(string Mode, string RulesHash, string InputCategory)
{
    public static BestKey Of(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new BestKey(summary.Mode, summary.RulesHash, summary.InputCategory);
    }
}

/// <summary>
/// In recording order, deduplicated by round ID. Above 500 entries, evict the oldest non-best,
/// or the oldest entry when every entry is a personal best.
/// </summary>
public sealed class PracticeHistory
{
    public const int MaxEntries = 500;
    private readonly List<PracticeSummary> _entries;

    public PracticeHistory(IEnumerable<PracticeSummary>? entries = null) => _entries = entries?.ToList() ?? new List<PracticeSummary>();

    public IReadOnlyList<PracticeSummary> Entries => _entries;

    /// <summary>Higher score wins, then fewer misses; a full tie keeps the earlier entry.</summary>
    public static bool IsBetter(PracticeSummary candidate, PracticeSummary current)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(current);
        return candidate.Score != current.Score ? candidate.Score > current.Score : candidate.Misses < current.Misses;
    }

    public bool Add(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (_entries.Exists(e => e.RoundId == summary.RoundId))
        {
            return false;
        }

        _entries.Add(summary);
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(EvictionIndex());
        }

        return true;
    }

    public PracticeSummary? BestFor(BestKey key)
    {
        PracticeSummary? best = null;
        foreach (PracticeSummary entry in _entries)
        {
            if (entry.Terminal == PracticeSummary.Completed && BestKey.Of(entry) == key && (best is null || IsBetter(entry, best)))
            {
                best = entry;
            }
        }

        return best;
    }

    /// <summary>The best entry of every configuration that has a completed round, in first-recorded order.</summary>
    public IReadOnlyList<PracticeSummary> Bests() =>
        _entries.Select(BestKey.Of).Distinct().Select(BestFor).OfType<PracticeSummary>().ToList();

    private int EvictionIndex()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (!ReferenceEquals(BestFor(BestKey.Of(_entries[i])), _entries[i]))
            {
                return i;
            }
        }

        return 0;
    }
}
