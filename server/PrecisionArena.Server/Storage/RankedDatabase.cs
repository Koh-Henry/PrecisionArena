using System;
using System.IO;
using System.Runtime.Versioning;
using Microsoft.Data.Sqlite;

namespace PrecisionArena.Server;

/// <summary>The ranked database cannot be used: the server must not start and admin must not touch it.</summary>
public sealed class RankedDatabaseException : Exception
{
    public RankedDatabaseException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The ranked database file (spec "The database"). Opening it proves that it is ours and of this version, so a foreign
/// or newer file is turned away before anything is written to it.
/// </summary>
public sealed class RankedDatabase
{
    public const int ApplicationId = 0x50415244; // "PARD"
    public const int SchemaVersion = 1;

    private const int NotADatabase = 26; // SQLITE_NOTADB

    private const string SchemaV1 = """
        CREATE TABLE players(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          steam_id INTEGER NOT NULL UNIQUE,
          first_seen_utc INTEGER,
          blocked INTEGER NOT NULL DEFAULT 0 CHECK(blocked IN (0,1)),
          block_reason TEXT) STRICT;
        CREATE TABLE rounds(
          seq INTEGER PRIMARY KEY AUTOINCREMENT,
          round_id INTEGER NOT NULL UNIQUE,
          player_id INTEGER NOT NULL REFERENCES players(id),
          board_id TEXT NOT NULL,
          status INTEGER NOT NULL CHECK(status IN (0,1)),
          abort_reason TEXT,
          score INTEGER NOT NULL, hits INTEGER NOT NULL, misses INTEGER NOT NULL,
          expired INTEGER NOT NULL, rejected INTEGER NOT NULL,
          accuracy_bp INTEGER NOT NULL, median_acq_ticks INTEGER, mean_acq_x1000 INTEGER,
          build_id TEXT NOT NULL, protection_status TEXT NOT NULL,
          protocol_version INTEGER NOT NULL, transport TEXT NOT NULL,
          replay_sha256 BLOB NOT NULL CHECK(length(replay_sha256)=32),
          ended_utc INTEGER NOT NULL,
          invalidated INTEGER NOT NULL DEFAULT 0 CHECK(invalidated IN (0,1)),
          invalid_reason TEXT) STRICT;
        CREATE INDEX rounds_player ON rounds(player_id, board_id, score DESC, misses, seq);
        CREATE TABLE replays(
          seq INTEGER PRIMARY KEY REFERENCES rounds(seq) ON DELETE CASCADE,
          gzip_json BLOB NOT NULL) STRICT;
        CREATE TABLE boards(
          board_id TEXT NOT NULL,
          player_id INTEGER NOT NULL REFERENCES players(id),
          score INTEGER NOT NULL, misses INTEGER NOT NULL,
          seq INTEGER NOT NULL REFERENCES rounds(seq),
          achieved_utc INTEGER NOT NULL,
          PRIMARY KEY(board_id, player_id)) STRICT, WITHOUT ROWID;
        CREATE INDEX boards_order ON boards(board_id, score DESC, misses, seq);
        CREATE INDEX boards_seq ON boards(seq);

        """;

    private readonly string _connectionString;

    private RankedDatabase(string path, int timeoutSeconds)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite, // never creates: OpenForServer makes the file itself, readable by its owner only
            ForeignKeys = true,
            DefaultTimeout = timeoutSeconds, // 0 would wait for a lock without limit
            Pooling = false,
        }.ToString();
    }

    public string Path { get; }

    /// <summary>Creates the database when there is none, or brings an empty file up to the schema.</summary>
    public static RankedDatabase OpenForServer(string path)
    {
        RequireAbsolute(path);
        if (!File.Exists(path))
        {
            try
            {
                CreateEmpty(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new RankedDatabaseException($"{path} could not be created: {e.Message}", e);
            }
        }

        var db = new RankedDatabase(path, timeoutSeconds: 5);
        db.Guarded(() =>
        {
            using SqliteConnection c = db.Connect();
            Identity first = LookAtIdentity(c);
            if (!first.IsEmpty)
            {
                RequireOurs(path, first);
            }

            using (SqliteTransaction t = c.BeginTransaction(deferred: false))
            {
                // Another process may have written the file since the first look.
                Identity locked = ReadIdentity(c);
                if (!locked.IsEmpty)
                {
                    RequireOurs(path, locked);
                }

                if (!OperatingSystem.IsWindows())
                {
                    // Only now that the file is ours or empty, and before anything is written.
                    MakePrivate(path, looseOnly: false);
                }

                if (locked.IsEmpty)
                {
                    Execute(c, SchemaV1 + $"PRAGMA application_id={ApplicationId};PRAGMA user_version={SchemaVersion};");
                }

                t.Commit();
            }

            // Only now: this writes to the file and persists, so a foreign one is turned away first.
            // SQLite can refuse this by answering with the old mode instead of failing.
            if (Text(c, "PRAGMA journal_mode=WAL") != "wal")
            {
                throw new RankedDatabaseException($"{path} could not be put into WAL mode");
            }
        });
        return db;
    }

    /// <summary>Opens an existing database of this version; admin never creates or migrates one.</summary>
    public static RankedDatabase OpenForAdmin(string path)
    {
        RequireAbsolute(path);
        if (!File.Exists(path))
        {
            throw new RankedDatabaseException($"no database at {path}");
        }

        var db = new RankedDatabase(path, timeoutSeconds: 30);
        db.Guarded(() =>
        {
            using SqliteConnection c = db.Connect();
            RequireOurs(path, LookAtIdentity(c));
            if (!OperatingSystem.IsWindows())
            {
                // While c is open, so that the -wal and -shm it may have added stay.
                MakePrivate(path, looseOnly: true);
            }
        });
        return db;
    }

    /// <summary>An open connection with the safe settings; the caller disposes it.</summary>
    public SqliteConnection Connect()
    {
        var c = new SqliteConnection(_connectionString);
        try
        {
            c.Open();
            Execute(c, "PRAGMA synchronous=FULL;PRAGMA secure_delete=ON");
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>Creates the file so that on Linux only its owner can read it; SQLite gives the WAL files the same mode.</summary>
    internal static void CreateEmpty(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        new FileStream(path, options).Dispose();
    }

    /// <summary>
    /// Makes the database and the files SQLite keeps beside it readable by their owner only; SQLite copies the mode to
    /// the files it adds later. A restored backup can be loose, and connecting may already have copied that to -wal and
    /// -shm. Taking the lock on an empty file has already added the journal.
    /// </summary>
    /// <param name="looseOnly">Only takes access away: a file that group and others can't reach is left alone, and a read-only file stays read-only.</param>
    [UnsupportedOSPlatform("windows")]
    private static void MakePrivate(string path, bool looseOnly)
    {
        const UnixFileMode ReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode Owner = ReadWrite | UnixFileMode.UserExecute;
        foreach (string suffix in (string[])["", "-journal", "-wal", "-shm"])
        {
            string file = path + suffix;
            if (suffix.Length > 0 && !File.Exists(file))
            {
                continue;
            }

            try
            {
                UnixFileMode mode = File.GetUnixFileMode(file);
                if (looseOnly && (mode & ~Owner) == 0)
                {
                    continue;
                }

                File.SetUnixFileMode(file, looseOnly ? mode & ReadWrite : ReadWrite);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new RankedDatabaseException($"{file} could not be made private: {e.Message}", e);
            }
        }
    }

    /// <summary>In one read transaction: another process may be writing the schema between two statements.</summary>
    private static Identity LookAtIdentity(SqliteConnection c)
    {
        using SqliteTransaction t = c.BeginTransaction(deferred: true);
        return ReadIdentity(c);
    }

    private static Identity ReadIdentity(SqliteConnection c) => new(
        Scalar(c, "PRAGMA application_id"), Scalar(c, "PRAGMA user_version"), Scalar(c, "SELECT COUNT(*) FROM sqlite_schema"));

    private static void RequireOurs(string path, Identity found)
    {
        if (found.ApplicationId != ApplicationId)
        {
            throw new RankedDatabaseException($"{path} is not a ranked database");
        }

        if (found.Version != SchemaVersion)
        {
            throw new RankedDatabaseException($"{path} is version {found.Version}, and this build needs {SchemaVersion}");
        }
    }

    private static void RequireAbsolute(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            throw new RankedDatabaseException("Ranked:DatabasePath must be an absolute path");
        }
    }

    // The SQL given to these three is constant: CommandText never carries a value from outside.
    private static void Execute(SqliteConnection c, string sql)
    {
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection c, string sql)
    {
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private static string Text(SqliteConnection c, string sql)
    {
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }

    private void Guarded(Action open)
    {
        try
        {
            open();
        }
        catch (SqliteException e)
        {
            throw new RankedDatabaseException(
                e.SqliteErrorCode == NotADatabase ? $"{Path} is not a ranked database" : $"{Path} could not be opened: {e.Message}", e);
        }
    }

    private readonly record struct Identity(long ApplicationId, long Version, long Objects)
    {
        public bool IsEmpty => this is { ApplicationId: 0, Version: 0, Objects: 0 };
    }
}
