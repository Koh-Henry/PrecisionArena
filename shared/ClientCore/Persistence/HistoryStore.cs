using System;
using System.IO;

namespace PrecisionArena.ClientCore;

public enum HistoryLoadStatus { Missing, Loaded, RecoveredFromBackup, Corrupt, NewerSchema }

public sealed record HistoryLoadResult(HistoryLoadStatus Status, PracticeHistory History, string? Message);

public sealed record SaveResult(bool Saved, string? Error)
{
    public static SaveResult Ok { get; } = new(true, null);

    /// <summary>Non-fatal maintenance problem after a successful save.</summary>
    public string? Warning { get; init; }

    public static SaveResult Failed(string error) => new(false, error);
}

/// <summary>
/// practice_history_v1.json with a .bak of the last good save. Saves write a flushed temp file and then replace.
/// Unreadable files are copied aside, never overwritten; a newer schema disables writes for the session.
/// </summary>
public sealed class HistoryStore
{
    public const string FileName = "practice_history_v1.json";

    private readonly IFileStore _files;
    private readonly string _directory;
    private readonly Func<DateTimeOffset> _utcNow;
    private bool _loaded;
    private bool _mainTrusted;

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
        var (main, mainError) = Read(MainPath);
        if (main?.Kind == HistoryParseKind.NewerSchema)
        {
            return ReadOnly(main, null, "History was written by a newer version of the game. It is kept unchanged.");
        }

        var (backup, backupError) = Read(BackupPath);
        if (backup?.Kind == HistoryParseKind.NewerSchema)
        {
            return ReadOnly(main, backup, "The history backup was written by a newer version of the game.");
        }

        if (mainError is not null)
        {
            return ReadOnly(main, backup, $"History could not be read ({mainError}).");
        }

        if (backupError is not null)
        {
            return ReadOnly(main, backup, $"The history backup could not be checked ({backupError}).");
        }

        if (backup?.Kind == HistoryParseKind.Invalid && !CorruptCopies.TryPreserve(_files, BackupPath, _utcNow()))
        {
            return ReadOnly(main, backup, "The history backup is unreadable and could not be copied aside.");
        }

        if (main?.Kind == HistoryParseKind.Invalid && !CorruptCopies.TryPreserve(_files, MainPath, _utcNow()))
        {
            return ReadOnly(main, backup, "History is unreadable and could not be copied aside.");
        }

        _loaded = true;
        _mainTrusted = main?.Kind == HistoryParseKind.Valid;
        if (main is { Kind: HistoryParseKind.Valid })
        {
            return new HistoryLoadResult(HistoryLoadStatus.Loaded, new PracticeHistory(main.Summaries), null);
        }

        if (backup is { Kind: HistoryParseKind.Valid })
        {
            string message = main is null ? "History was missing. The last good copy was restored." : $"History was unreadable ({main.Error}). The last good copy was restored.";
            return new HistoryLoadResult(HistoryLoadStatus.RecoveredFromBackup, new PracticeHistory(backup.Summaries), message);
        }

        return main is null
            ? new HistoryLoadResult(HistoryLoadStatus.Missing, new PracticeHistory(), null)
            : new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), $"History was unreadable ({main.Error}) and no good copy exists. The file was kept and a new history was started.");
    }

    public SaveResult Save(PracticeHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!_loaded && WritesEnabled)
        {
            // A direct first save needs the same protection against overwriting unknown files as startup.
            Load();
        }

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
            _files.TryDeleteTemp(TempPath);
            return SaveResult.Failed(ex.Message);
        }
    }

    private HistoryLoadResult ReadOnly(HistoryParse? main, HistoryParse? backup, string reason)
    {
        WritesEnabled = false;
        HistoryLoadStatus status = (main?.Kind, backup?.Kind) switch
        {
            (HistoryParseKind.NewerSchema, _) or (_, HistoryParseKind.NewerSchema) => HistoryLoadStatus.NewerSchema,
            (HistoryParseKind.Valid, _) => HistoryLoadStatus.Loaded,
            (_, HistoryParseKind.Valid) => HistoryLoadStatus.RecoveredFromBackup,
            _ => HistoryLoadStatus.Corrupt,
        };
        HistoryParse? source = main?.Kind == HistoryParseKind.Valid ? main : backup;
        string message = source?.Kind == HistoryParseKind.Valid ? "History is shown, but new results will not be saved." : "New results will not be saved.";
        return new HistoryLoadResult(status, new PracticeHistory(source?.Summaries), reason + " " + message);
    }

    private (HistoryParse? Content, string? ReadError) Read(string path)
    {
        try
        {
            if (!_files.Exists(path))
            {
                return (null, null);
            }

            // If the version cannot be checked safely, leave the file in place and disable rotation.
            return _files.Length(path) > HistoryJson.MaxBytes
                ? (null, "the file is larger than 2 MiB")
                : (HistoryJson.Parse(_files.ReadAllBytes(path)), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
    }
}
