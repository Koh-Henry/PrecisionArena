using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Opt-in replay files: replays/&lt;utc&gt;-&lt;roundId&gt;.json, newest 20 kept. Names hold only formatted numbers.</summary>
public sealed class ReplayArchive
{
    public const string DirectoryName = "replays";
    public const int MaxFiles = 20;

    private readonly IFileStore _files;
    private readonly string _directory;

    public ReplayArchive(IFileStore files, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = Path.Combine(dataDirectory, DirectoryName);
    }

    public SaveResult Save(ReplayRecord replay, long roundId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(replay);
        byte[] bytes = Encoding.UTF8.GetBytes(ReplaySerializer.Serialize(replay));
        return bytes.Length > ReplaySerializer.MaxBytes
            ? SaveResult.Failed("the replay is larger than 4 MiB")
            : RoundArchive.Save(_files, _directory, at, roundId, bytes, MaxFiles);
    }
}

public sealed record RecordOutcome(bool Saved, string? Message, bool NewPersonalBest, PracticeSummary? PreviousBest, PracticeSummary Summary);

/// <summary>Finished round → summary → history → save → optional replay. Runs at round end, never in the input path.</summary>
public sealed class PracticeRecorder
{
    private readonly HistoryStore _store;
    private readonly ReplayArchive _replays;
    private readonly HashSet<long> _unsaved = new();

    public PracticeRecorder(PracticeHistory history, HistoryStore store, ReplayArchive replays)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(replays);
        History = history;
        _store = store;
        _replays = replays;
    }

    public PracticeHistory History { get; }

    public RecordOutcome Record(CompletedRound round, DateTimeOffset at, bool saveReplay)
    {
        PracticeSummary summary = PracticeSummary.From(round, at);
        BestKey key = BestKey.Of(summary);
        PracticeSummary? previous = History.BestFor(key);
        bool added = History.Add(summary);
        if (!added)
        {
            PracticeSummary original = History.Entries.First(e => e.RoundId == summary.RoundId);
            // Redelivery can arrive later. Keep the first recording time and reject a different result.
            if (original != summary with { RecordedAtUtc = original.RecordedAtUtc })
            {
                return new RecordOutcome(false, "Not saved: another result has the same round ID.", false, previous, summary);
            }

            if (!_unsaved.Contains(summary.RoundId))
            {
                return new RecordOutcome(true, null, false, previous, original);
            }

            summary = original;
        }

        bool newBest = added && summary.Terminal == PracticeSummary.Completed && ReferenceEquals(History.BestFor(key), summary);
        SaveResult saved = _store.Save(History);
        if (saved.Saved)
        {
            // Each successful write includes every pending entry still in history.
            _unsaved.Clear();
        }
        else
        {
            _unsaved.Add(summary.RoundId);
            if (_unsaved.Count > PracticeHistory.MaxEntries)
            {
                _unsaved.IntersectWith(History.Entries.Select(e => e.RoundId));
            }
        }

        string? message = saved.Saved ? null : "Not saved: " + saved.Error;
        if (added && saveReplay)
        {
            SaveResult replay = _replays.Save(round.Replay, summary.RoundId, at);
            string? note = !replay.Saved ? "Replay not saved: " + replay.Error
                : replay.Warning is { } warning ? "Replay saved. " + warning : null;
            if (note is not null)
            {
                message = message is null ? note : message + " " + note;
            }
        }

        return new RecordOutcome(saved.Saved, message, newBest, previous, summary);
    }
}
