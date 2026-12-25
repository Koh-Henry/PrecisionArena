using System;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

internal static class RankedSchema
{
    // These v1 definitions also identify the schema on reopen, including keys, checks and cascades.
    private static readonly string[] Tables =
    [
        """
        CREATE TABLE players (
            steam TEXT PRIMARY KEY CHECK (
                steam GLOB '[1-9]*' AND steam NOT GLOB '*[^0-9]*' AND instr(steam, char(0)) = 0
                AND (length(steam) < 20 OR (length(steam) = 20 AND steam <= '18446744073709551615'))
            ),
            first_seen_ms INTEGER,
            blocked INTEGER NOT NULL DEFAULT 0 CHECK (blocked IN (0, 1)),
            block_reason TEXT
        ) STRICT
        """,
        """
        CREATE TABLE boards (
            board TEXT PRIMARY KEY,
            rules_hash TEXT NOT NULL,
            generator INTEGER NOT NULL,
            timing INTEGER NOT NULL
        ) STRICT
        """,
        """
        CREATE TABLE rounds (
            seq INTEGER PRIMARY KEY AUTOINCREMENT,
            round_id INTEGER NOT NULL UNIQUE,
            steam TEXT NOT NULL REFERENCES players(steam),
            board TEXT NOT NULL REFERENCES boards(board),
            finished_ms INTEGER NOT NULL,
            terminal TEXT NOT NULL,
            tick INTEGER NOT NULL,
            abort_reason TEXT,
            hits INTEGER NOT NULL,
            misses INTEGER NOT NULL,
            expired INTEGER NOT NULL,
            rejected INTEGER NOT NULL,
            score INTEGER NOT NULL,
            accuracy_bp INTEGER NOT NULL,
            median_ticks INTEGER,
            mean_ticks_x1000 INTEGER,
            build_id TEXT NOT NULL,
            protection_status TEXT NOT NULL,
            protocol_version INTEGER NOT NULL,
            transport TEXT NOT NULL,
            replay_hash BLOB NOT NULL,
            invalidated INTEGER NOT NULL DEFAULT 0 CHECK (invalidated IN (0, 1)),
            invalid_reason TEXT
        ) STRICT
        """,
        """
        CREATE TABLE replays (
            round_id INTEGER PRIMARY KEY REFERENCES rounds(round_id) ON DELETE CASCADE,
            gzip BLOB NOT NULL
        ) STRICT
        """,
        """
        CREATE TABLE storage_health (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            probe INTEGER NOT NULL DEFAULT 0 CHECK (probe IN (0, 1))
        ) STRICT
        """,
    ];

    internal static void Initialize(SqliteConnection db)
    {
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        bool empty = ReadVersion(command) == 0;
        if (empty)
        {
            command.CommandText = "SELECT count(*) FROM sqlite_schema";
            if (command.ExecuteScalar() is not 0L)
            {
                throw new InvalidDataException("Unrecognized unversioned database.");
            }
        }
        else
        {
            Validate(db, tx);
        }

        RankedDatabase.RestrictAccess(db.DataSource);
        if (empty)
        {
            foreach (string table in Tables)
            {
                command.CommandText = table;
                command.ExecuteNonQuery();
            }

            command.CommandText = "INSERT INTO storage_health(id) VALUES (1); PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        command.CommandText = """
            CREATE INDEX IF NOT EXISTS rounds_by_board
            ON rounds(board, terminal, invalidated, steam, score DESC, misses, seq)
            """;
        command.ExecuteNonQuery();
        EnsureBoard(db, tx, RankedRound.RulesHash, RankedTargetSource.GeneratorVersion, TimingRules.V1.Version);
        tx.Commit();
    }

    private static long ReadVersion(SqliteCommand command)
    {
        // The original playtest schema has no application ID. A different application
        // may also use version 1 or own an otherwise empty file.
        command.CommandText = "PRAGMA application_id";
        if (command.ExecuteScalar() is not 0L)
        {
            throw new InvalidDataException("Foreign database application ID.");
        }

        command.CommandText = "PRAGMA user_version";
        return (long)command.ExecuteScalar()!;
    }

    internal static void Validate(SqliteConnection db, SqliteTransaction? tx = null)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (ReadVersion(command) != 1)
        {
            throw new InvalidDataException("Unsupported ranked database version.");
        }

        // Only v1 tables and their indexes are recognized. A BEFORE INSERT trigger could run
        // even if EnsureBoard encounters an existing board and resolves the conflict by doing nothing.
        command.CommandText = "SELECT sql FROM sqlite_schema WHERE type <> 'index' AND name NOT GLOB 'sqlite_*'";
        int count = 0;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (Array.IndexOf(Tables, reader.GetString(0).ReplaceLineEndings("\n")) < 0)
                {
                    throw new InvalidDataException("Unrecognized ranked schema object.");
                }

                count++;
            }
        }

        command.CommandText = "SELECT probe FROM storage_health WHERE id = 1";
        if (count != Tables.Length || command.ExecuteScalar() is not (0L or 1L))
        {
            throw new InvalidDataException("Incomplete ranked database.");
        }
    }

    internal static string EnsureBoard(SqliteConnection db, SqliteTransaction tx, string rulesHash, int generator, int timing)
    {
        string board = RankedBoard.IdFor(rulesHash, generator, timing);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO boards(board, rules_hash, generator, timing) VALUES ($board, $hash, $generator, $timing)
            ON CONFLICT(board) DO NOTHING;
            SELECT 1 FROM boards
            WHERE board = $board AND rules_hash = $hash AND generator = $generator AND timing = $timing;
            """;
        command.Parameters.AddWithValue("$board", board);
        command.Parameters.AddWithValue("$hash", rulesHash);
        command.Parameters.AddWithValue("$generator", generator);
        command.Parameters.AddWithValue("$timing", timing);
        if (command.ExecuteScalar() is not 1L)
        {
            throw new InvalidDataException("Ranked board pins do not match.");
        }

        return board;
    }
}
