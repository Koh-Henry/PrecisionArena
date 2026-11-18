using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PrecisionArena.ClientCore;

public enum HistoryLoadStatus { Missing, Loaded, RecoveredFromBackup, Corrupt, NewerSchema }

public sealed record HistoryLoadResult(HistoryLoadStatus Status, PracticeHistory History, string? Message);

public sealed record SaveResult(bool Saved, string? Error)
{
    public static SaveResult Ok { get; } = new(true, null);

    public static SaveResult Failed(string error) => new(false, error);
}

/// <summary>
/// practice_history_v1.json with a .bak of the last good save. Saves write a flushed temp file and then replace.
/// Unreadable files are copied aside, never overwritten; a newer schema disables writes for the session.
/// </summary>
public sealed class HistoryStore
{
    public const string FileName = "practice_history_v1.json";
    public const int MaxCorruptCopies = 3;

    private readonly IFileStore _files;
    private readonly string _directory;
    private readonly Func<DateTimeOffset> _utcNow;
    private bool _mainTrusted = true;

    public HistoryStore(IFileStore files, string dataDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = dataDirectory;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        MainPath = Path.Combine(dataDirectory, FileName);
    }

    public string MainPath { get; }

    public string BackupPath => MainPath + ".bak";

    public string TempPath => MainPath + ".tmp";

    public bool WritesEnabled { get; private set; } = true;

    public HistoryLoadResult Load()
    {
        try
        {
            return LoadCore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), $"History could not be read ({ex.Message}). New results will not be saved.");
        }
    }

    public SaveResult Save(PracticeHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!WritesEnabled)
        {
            return SaveResult.Failed("history writes are disabled for this session");
        }

        try
        {
            byte[] bytes = HistoryJson.Serialize(history.Entries);
            _files.CreateDirectory(_directory);
            _files.WriteFlushed(TempPath, bytes);
            if (_mainTrusted && _files.Exists(MainPath))
            {
                _files.Replace(TempPath, MainPath, BackupPath);
            }
            else
            {
                // An untrusted main file was already copied aside; replacing it would push it into .bak over the good copy.
                _files.Move(TempPath, MainPath, overwrite: true);
                _mainTrusted = true;
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(TempPath);
            return SaveResult.Failed(ex.Message);
        }
    }

    private HistoryLoadResult LoadCore()
    {
        bool mainExists = _files.Exists(MainPath);
        HistoryParse? main = mainExists ? Read(MainPath) : null;
        HistoryParse? backup = _files.Exists(BackupPath) ? Read(BackupPath) : null;
        if (main?.Kind == HistoryParseKind.NewerSchema || backup?.Kind == HistoryParseKind.NewerSchema)
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.NewerSchema, new PracticeHistory(), "History was written by a newer version of the game. It is kept unchanged, and new results will not be saved.");
        }

        if (main is { Kind: HistoryParseKind.Valid })
        {
            return new HistoryLoadResult(HistoryLoadStatus.Loaded, new PracticeHistory(main.Summaries), null);
        }

        if (mainExists && !TryPreserveCorrupt())
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), "History is unreadable and could not be copied aside. New results will not be saved.");
        }

        _mainTrusted = false;
        if (backup is { Kind: HistoryParseKind.Valid })
        {
            string message = mainExists ? $"History was unreadable ({main!.Error}); the last good copy was restored." : "History was missing; the last good copy was restored.";
            return new HistoryLoadResult(HistoryLoadStatus.RecoveredFromBackup, new PracticeHistory(backup.Summaries), message);
        }

        return mainExists
            ? new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), $"History was unreadable ({main!.Error}) and no good copy exists. The file was kept and a new history was started.")
            : new HistoryLoadResult(HistoryLoadStatus.Missing, new PracticeHistory(), null);
    }

    private HistoryParse Read(string path) =>
        _files.Length(path) > HistoryJson.MaxBytes ? HistoryParse.Invalid("the file is larger than 2 MiB") : HistoryJson.Parse(_files.ReadAllBytes(path));

    private bool TryPreserveCorrupt()
    {
        try
        {
            string stamp = _utcNow().UtcDateTime.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            _files.Copy(MainPath, $"{MainPath}.corrupt-{stamp}");
            IReadOnlyList<string> copies = _files.List(_directory, FileName + ".corrupt-*");
            for (int i = 0; i < copies.Count - MaxCorruptCopies; i++)
            {
                _files.Delete(copies[i]);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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
            // Best effort: a leftover temp file is overwritten by the next save.
        }
    }
}
