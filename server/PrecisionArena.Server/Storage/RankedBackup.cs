using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace PrecisionArena.Server;

/// <summary>Online snapshot to a new standalone file, checked through fresh connections.</summary>
internal static class RankedBackup
{
    public static void Create(RankedDatabase source, string destination)
    {
        string path = Path.GetFullPath(destination);
        string staging = path + ".partial";
        RequireUnused(path);
        RequireUnused(staging);
        RankedDatabase.CreatePrivateFile(staging);
        try
        {
            Copy(source, staging);
            Check(staging);
            RequireUnused(path);
            File.Move(staging, path, overwrite: false);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    private static void RequireUnused(string path)
    {
        if (Path.Exists(path))
        {
            throw new IOException("Backup destination already exists.");
        }

        // Neither reuse an old journal nor let a new copy become another database's journal.
        foreach (string suffix in new[] { "-wal", "-shm", "-journal", ".lock" })
        {
            if (Path.Exists(path + suffix) ||
                (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && File.Exists(path[..^suffix.Length])))
            {
                throw new IOException("Backup conflicts with database files.");
            }
        }
    }

    private static void Copy(RankedDatabase source, string path)
    {
        using var reader = source.Open(readOnly: true);
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = reader.DefaultTimeout,
            ForeignKeys = true,
        };
        using var copy = new SqliteConnection(options.ToString());
        copy.Open();
        using var command = copy.CreateCommand();
        command.CommandText = "PRAGMA synchronous = FULL";
        command.ExecuteNonQuery();
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                reader.BackupDatabase(copy);
                break;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && elapsed.Elapsed.TotalSeconds < reader.DefaultTimeout)
            {
                // A temporary SQLITE_BUSY or SQLITE_LOCKED can be retried in this local process.
                Thread.Sleep(25);
            }
        }

        // Keep the archive self-contained, even when it is reopened for read-only verification.
        command.CommandText = "PRAGMA journal_mode = DELETE";
        if (command.ExecuteScalar() is not "delete")
        {
            throw new IOException("Could not finalize the ranked backup.");
        }
    }

    private static void Check(string path)
    {
        // SQLite can skip CHECK constraints during integrity_check on a read-only connection.
        using var copy = new RankedDatabase(path).Open(readOnly: false);
        using var command = copy.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        if (command.ExecuteScalar() is not "ok")
        {
            throw new InvalidDataException("Ranked backup failed integrity check.");
        }

        command.CommandText = "PRAGMA foreign_key_check";
        if (command.ExecuteScalar() is not null || AdminInspection.Verify(path, null, TextWriter.Null, TextWriter.Null) != 0)
        {
            throw new InvalidDataException("Ranked backup failed verification.");
        }
    }
}
