using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        string path = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:yyyyMMddTHHmmssfffZ}-{roundId}.json"));
        string temp = path + ".tmp";
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(ReplaySerializer.Serialize(replay));
            if (bytes.Length > ReplaySerializer.MaxBytes)
            {
                return SaveResult.Failed("the replay is larger than 4 MiB");
            }

            _files.CreateDirectory(_directory);
            _files.WriteFlushed(temp, bytes);
            _files.Move(temp, path, overwrite: true);
            IReadOnlyList<string> saved = _files.List(_directory, "*.json");
            for (int i = 0; i < saved.Count - MaxFiles; i++)
            {
                _files.Delete(saved[i]);
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return SaveResult.Failed(ex.Message);
        }
    }

    // Best effort: pruning lists only *.json, so a leftover temp file would never be cleaned up otherwise.
    private void TryDelete(string path)
    {
        try
        {
            if (_files.Exists(path))
            {
                _files.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The temp name is unique per round, so a leftover never blocks a later save.
        }
    }
}

public sealed record RecordOutcome(bool Saved, string? Message, bool NewPersonalBest, PracticeSummary? PreviousBest, PracticeSummary Summary);

/// <summary>Finished round → summary → history → save → optional replay. Runs at round end, never in the input path.</summary>
public sealed class PracticeRecorder
{
    private readonly HistoryStore _store;
    private readonly ReplayArchive _replays;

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
        if (!History.Add(summary))
        {
            return new RecordOutcome(true, null, false, previous, summary);
        }

        bool newBest = summary.Terminal == PracticeSummary.Completed && ReferenceEquals(History.BestFor(key), summary);
        SaveResult saved = _store.Save(History);
        string? message = saved.Saved ? null : "Not saved: " + saved.Error;
        if (saveReplay)
        {
            SaveResult replay = _replays.Save(round.Replay, summary.RoundId, at);
            if (!replay.Saved)
            {
                message = (message is null ? string.Empty : message + " ") + "Replay not saved: " + replay.Error;
            }
        }

        return new RecordOutcome(saved.Saved, message, newBest, previous, summary);
    }
}
