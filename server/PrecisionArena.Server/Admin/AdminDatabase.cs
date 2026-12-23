using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>
/// What each admin command does to the database; it returns <see cref="AdminCli"/>'s exit codes. The server may be
/// running, so every write is an immediate transaction and every long read or delete is split into short ones.
/// </summary>
internal sealed class AdminDatabase
{
    private static readonly TimeSpan CheckpointPause = TimeSpan.FromMilliseconds(500);

    private const string LogNotEmptied =
        "deleted data may still be in the log file: run the same command again; stopping the server first makes it certain";

    // Microsoft.Data.Sqlite tries a busy lock again every 150 ms, so a waiting save tries at least once in this time.
    internal static readonly TimeSpan BatchPause = TimeSpan.FromMilliseconds(200);

    // LEFT JOINs, so that a round without its player or replay is reported and not passed over.
    private const string RoundBySeq = """
        SELECT r.round_id, p.steam_id, r.board_id, r.status, r.abort_reason, r.hits, r.misses, r.expired, r.rejected,
               r.score, r.accuracy_bp, r.median_acq_ticks, r.mean_acq_x1000, r.build_id, r.protection_status,
               r.protocol_version, r.transport, r.replay_sha256, x.gzip_json
        FROM rounds r LEFT JOIN players p ON p.id = r.player_id LEFT JOIN replays x ON x.seq = r.seq
        WHERE r.seq = $seq
        """;

    /// <summary>Every board entry that is not its player's best round that counts, and every one that is missing.</summary>
    private const string WrongEntries = """
        SELECT p.steam_id, k.board_id FROM (
          SELECT player_id, board_id FROM boards
          UNION SELECT player_id, board_id FROM rounds WHERE status = 0 AND invalidated = 0) k
        JOIN players p ON p.id = k.player_id
        LEFT JOIN boards b ON b.player_id = k.player_id AND b.board_id = k.board_id
        LEFT JOIN rounds r ON r.seq = (
          SELECT seq FROM rounds WHERE player_id = k.player_id AND board_id = k.board_id AND status = 0 AND invalidated = 0
          ORDER BY score DESC, misses, seq LIMIT 1)
        WHERE b.seq IS NOT r.seq OR b.score IS NOT r.score OR b.misses IS NOT r.misses OR b.achieved_utc IS NOT r.ended_utc
        """;

    private readonly RankedDatabase _db;
    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly TimeSpan _checkpointPatience;
    private readonly int _forgetBatch;
    private readonly Action? _betweenForgetBatches;

    public AdminDatabase(RankedDatabase db, TextWriter output, TextWriter error, TimeSpan checkpointPatience,
        int forgetBatch, Action? betweenForgetBatches)
    {
        _db = db;
        _output = output;
        _error = error;
        _checkpointPatience = checkpointPatience;
        _forgetBatch = forgetBatch;
        _betweenForgetBatches = betweenForgetBatches;
    }

    public int Verify(long roundId)
    {
        using SqliteConnection c = _db.Connect();
        var totals = new Totals();
        if (Scalar(c, "SELECT seq FROM rounds WHERE round_id = $round", ("$round", roundId)) is not long seq
            || !VerifyRound(c, seq, roundId, totals))
        {
            return Unknown("round");
        }

        return Report(totals, wrongEntries: 0);
    }

    public int VerifyAll()
    {
        using SqliteConnection c = _db.Connect();
        var totals = new Totals();
        long last = (long)Scalar(c, "SELECT COALESCE(MAX(seq), 0) FROM rounds")!;
        long after = 0;
        while (true)
        {
            // One short read per round, so that a long run never stops the log from being checkpointed.
            long seq, roundId;
            using (SqliteCommand next = Command(
                c, "SELECT seq, round_id FROM rounds WHERE seq > $after AND seq <= $last ORDER BY seq LIMIT 1",
                ("$after", after), ("$last", last)))
            using (SqliteDataReader r = next.ExecuteReader())
            {
                if (!r.Read())
                {
                    break;
                }

                (seq, roundId) = (r.GetInt64(0), r.GetInt64(1));
            }

            VerifyRound(c, seq, roundId, totals);
            after = seq;
        }

        // Read to the end before printing: a paused pager must not leave a read open, which would hold back the log.
        var wrong = new List<(ulong SteamId, string Board)>();
        using (SqliteCommand command = Command(c, WrongEntries))
        using (SqliteDataReader r = command.ExecuteReader())
        {
            while (r.Read())
            {
                wrong.Add((unchecked((ulong)r.GetInt64(0)), r.GetString(1)));
            }
        }

        foreach ((ulong steamId, string board) in wrong)
        {
            Say($"board entry of {Text(steamId)} on {board}: not their best round");
        }

        return Report(totals, wrong.Count);
    }

    /// <summary>Flags the round, or clears the flag when <paramref name="reason"/> is null, and works out the entry again.</summary>
    public int Invalidate(long roundId, string? reason)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: false);
        long seq, player;
        string board;
        bool invalidated;
        using (SqliteCommand find = Command(
            c, "SELECT seq, player_id, board_id, invalidated FROM rounds WHERE round_id = $round", ("$round", roundId)))
        using (SqliteDataReader r = find.ExecuteReader())
        {
            if (!r.Read())
            {
                return Unknown("round");
            }

            (seq, player, board, invalidated) = (r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3) != 0);
        }

        if (invalidated == (reason is not null))
        {
            Say(invalidated ? "already invalidated: the first reason is kept" : "not invalidated: nothing to undo");
            return AdminCli.Done;
        }

        Execute(c, "UPDATE rounds SET invalidated = $flag, invalid_reason = $reason WHERE seq = $seq",
            ("$flag", reason is null ? 0 : 1), ("$reason", reason), ("$seq", seq));
        Execute(c, "DELETE FROM boards WHERE board_id = $board AND player_id = $player", ("$board", board), ("$player", player));
        Execute(c, BoardSql.Recompute, ("$board", board), ("$player", player));
        t.Commit();
        Say(reason is null ? "restored" : "invalidated");
        return AdminCli.Done;
    }

    public int Block(ulong steamId, string? reason)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: false);
        int changed = Execute(c, """
            INSERT INTO players(steam_id, blocked, block_reason) VALUES($steam, 1, $reason)
            ON CONFLICT(steam_id) DO UPDATE SET blocked = 1, block_reason = $reason WHERE players.blocked = 0
            """, ("$steam", unchecked((long)steamId)), ("$reason", reason));
        t.Commit();
        Say(changed > 0 ? "blocked" : "already blocked: the first reason is kept");
        return AdminCli.Done;
    }

    public int Unblock(ulong steamId)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: false);
        long id;
        bool onlyBlock;
        using (SqliteCommand find = Command(
            c, "SELECT id, first_seen_utc IS NULL FROM players WHERE steam_id = $steam", ("$steam", unchecked((long)steamId))))
        using (SqliteDataReader r = find.ExecuteReader())
        {
            if (!r.Read())
            {
                return Unknown("Steam ID");
            }

            (id, onlyBlock) = (r.GetInt64(0), r.GetInt64(1) != 0);
        }

        // A player never seen has a row only because of the block.
        Execute(c, onlyBlock
            ? "DELETE FROM players WHERE id = $id"
            : "UPDATE players SET blocked = 0, block_reason = NULL WHERE id = $id", ("$id", id));
        t.Commit();
        Say("unblocked");
        return AdminCli.Done;
    }

    public int Forget(ulong steamId, bool yes)
    {
        long steam = unchecked((long)steamId);
        using SqliteConnection c = _db.Connect();
        long id;
        using (SqliteTransaction t = c.BeginTransaction(deferred: true)) // so that the counts agree
        {
            if (Scalar(c, "SELECT id FROM players WHERE steam_id = $steam", ("$steam", steam)) is not long found)
            {
                t.Rollback(); // no checkpoint can run inside a transaction
                // An earlier forget may have deleted the player and then failed to empty the log.
                if (yes)
                {
                    if (EmptyTheLog(c) != AdminCli.Done)
                    {
                        return AdminCli.Failed;
                    }

                    Say("the log file is empty");
                }

                return Unknown("Steam ID");
            }

            id = found;
            if (!yes)
            {
                long rounds = Count(c, "SELECT COUNT(*) FROM rounds WHERE player_id = $id", id);
                long replays = Count(c, "SELECT COUNT(*) FROM replays WHERE seq IN (SELECT seq FROM rounds WHERE player_id = $id)", id);
                long entries = Count(c, "SELECT COUNT(*) FROM boards WHERE player_id = $id", id);
                bool blocked = Count(c, "SELECT blocked FROM players WHERE id = $id", id) != 0;
                Say("would delete " + What(rounds, replays, entries) + PlayerToo(blocked));
                Say("nothing was changed: add --yes to delete");
                return AdminCli.Usage;
            }
        }

        DeleteInBatches(c, steam, id);
        return EmptyTheLog(c);
    }

    /// <summary>
    /// Deletes a player in short transactions, because a save waits only a few seconds for the write lock and one
    /// transaction over a long history holds it longer. Every batch clears the board first, because a save between two
    /// batches can put an entry back; the last one also removes the player.
    /// </summary>
    private void DeleteInBatches(SqliteConnection c, long steam, long id)
    {
        const string Batch = "SELECT seq FROM rounds WHERE player_id = $id LIMIT $batch";
        long rounds = 0, replays = 0, entries = 0;
        bool told = false;
        try
        {
            while (true)
            {
                using (SqliteTransaction t = c.BeginTransaction(deferred: false))
                {
                    // By the internal id, which is never reused, so that no other row can be hit.
                    if (Scalar(c, "SELECT blocked FROM players WHERE id = $id", ("$id", id)) is not long blocked)
                    {
                        Say($"deleted {What(rounds, replays, entries)}; another command removed the player meanwhile");
                        return;
                    }

                    bool last = (long)Scalar(c, $"SELECT COUNT(*) FROM ({Batch} + 1)", ("$id", id), ("$batch", _forgetBatch))!
                        <= _forgetBatch;
                    // In this order for the foreign keys; replays go with their rounds.
                    int newEntries = Execute(c, "DELETE FROM boards WHERE player_id = $id", ("$id", id));
                    long newReplays = (long)Scalar(
                        c, $"SELECT COUNT(*) FROM replays WHERE seq IN ({Batch})", ("$id", id), ("$batch", _forgetBatch))!;
                    int newRounds = Execute(
                        c, $"DELETE FROM rounds WHERE seq IN ({Batch})", ("$id", id), ("$batch", _forgetBatch));
                    if (last)
                    {
                        Execute(c, "DELETE FROM players WHERE id = $id", ("$id", id));
                        if (blocked != 0)
                        {
                            // A new id, so that a save that is late for the old one still fails.
                            Execute(c, "INSERT INTO players(steam_id, blocked) VALUES($steam, 1)", ("$steam", steam));
                        }
                    }

                    t.Commit();
                    (rounds, replays, entries) = (rounds + newRounds, replays + newReplays, entries + newEntries);
                    if (last)
                    {
                        Say("deleted " + What(rounds, replays, entries) + PlayerToo(blocked != 0));
                        return;
                    }
                }

                if (!told)
                {
                    // Said before it can matter: a killed process prints nothing.
                    Say("deleting in batches: if this stops early, run the same command again to finish it");
                    told = true;
                }

                _betweenForgetBatches?.Invoke();
                Thread.Sleep(BatchPause); // no lock is held, so a waiting save gets in
            }
        }
        catch (Exception e) when (e is SqliteException or IOException)
        {
            AdminCli.Line(_error,
                $"forget did not finish, {Text(rounds)} rounds deleted so far: run the same command again to finish it");
            throw;
        }
    }

    private static string What(long rounds, long replays, long entries) =>
        $"{Text(rounds)} rounds, {Text(replays)} replays, {Text(entries)} board entries";

    private static string PlayerToo(bool blocked) =>
        " and the player" + (blocked ? " (the block stays, without its reason)" : string.Empty);

    public int Backup(string path)
    {
        string target = Path.GetFullPath(path);
        string partial = target + ".partial";
        if (Path.Exists(target) || Path.Exists(partial))
        {
            AdminCli.Line(_error, $"{(Path.Exists(target) ? target : partial)} exists: nothing is overwritten");
            return AdminCli.Failed;
        }

        RankedDatabase.CreateEmpty(partial); // private from the start, and fails if someone else just made it
        try
        {
            using (SqliteConnection source = _db.Connect())
            using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = partial,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 30,
            }.ToString()))
            {
                copy.Open();
                source.BackupDatabase(copy);
                // One file: a backup that needs its -wal beside it is easy to copy incompletely.
                if (Scalar(copy, "PRAGMA journal_mode=DELETE") is not "delete" || Scalar(copy, "PRAGMA quick_check") is not "ok")
                {
                    throw new IOException("the copy failed its check: no backup was made");
                }
            }

            File.Move(partial, target, overwrite: false);
        }
        catch
        {
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                File.Delete(partial + suffix);
            }

            throw;
        }

        Say("backup written to " + target);
        return AdminCli.Done;
    }

    public int Stats()
    {
        using SqliteConnection c = _db.Connect();
        using (SqliteCommand command = Command(c, """
            SELECT (SELECT COUNT(*) FROM rounds WHERE status = 0), (SELECT COUNT(*) FROM rounds WHERE status = 1),
                   (SELECT COUNT(*) FROM rounds WHERE invalidated = 1),
                   (SELECT COUNT(*) FROM players), (SELECT COUNT(*) FROM players WHERE blocked = 1)
            """))
        using (SqliteDataReader r = command.ExecuteReader())
        {
            r.Read();
            Say($"rounds: {Text(r.GetInt64(0))} completed, {Text(r.GetInt64(1))} aborted, {Text(r.GetInt64(2))} invalidated");
            Say($"players: {Text(r.GetInt64(3))}, {Text(r.GetInt64(4))} blocked");
        }

        var log = new FileInfo(_db.Path + "-wal");
        Say("database bytes: " + Text(new FileInfo(_db.Path).Length));
        Say("log bytes: " + Text(log.Exists ? log.Length : 0));
        Say("free disk bytes: " + FreeBytes());
        return AdminCli.Done;
    }

    private string FreeBytes()
    {
        try
        {
            return Text(new DriveInfo(Path.GetDirectoryName(_db.Path)!).AvailableFreeSpace);
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "unknown"; // a network path has no drive to ask
        }
    }

    /// <summary>The log still holds the deleted pages' old content until it is truncated, which a reader can hold up.</summary>
    private int EmptyTheLog(SqliteConnection c)
    {
        var waited = Stopwatch.StartNew();
        try
        {
            while ((long)Scalar(c, "PRAGMA wal_checkpoint(TRUNCATE)")! != 0)
            {
                if (waited.Elapsed >= _checkpointPatience)
                {
                    AdminCli.Line(_error, LogNotEmptied);
                    return AdminCli.Failed;
                }

                Thread.Sleep(CheckpointPause);
            }
        }
        catch (Exception e) when (e is SqliteException or IOException)
        {
            // Stopping the server cures a busy log, not a read-only file or a full disk.
            AdminCli.Line(_error, "deleted data may still be in the log file: fix the error below, then run the same command again");
            throw;
        }

        return AdminCli.Done;
    }

    /// <summary>Audits one round and prints it if it fails. False when the round is gone.</summary>
    private bool VerifyRound(SqliteConnection c, long seq, long roundId, Totals totals)
    {
        StoredRoundReport report;
        using (SqliteCommand command = Command(c, RoundBySeq, ("$seq", seq)))
        using (SqliteDataReader r = command.ExecuteReader())
        {
            if (!r.Read())
            {
                return false;
            }

            try
            {
                report = Audit(r);
            }
            // A NULL or a number out of range in one row must not stop the run.
            catch (Exception e) when (e is InvalidOperationException or InvalidCastException or OverflowException)
            {
                report = new StoredRoundReport(StoredRoundVerdict.Failed, ["row: unreadable: " + e.Message]);
            }
        }

        switch (report.Verdict)
        {
            case StoredRoundVerdict.Ok:
                totals.Ok++;
                break;
            case StoredRoundVerdict.OldBoard:
                totals.OldBoard++;
                break;
            default:
                totals.Failed++;
                Say($"round {Text(roundId)}: failed");
                foreach (string mismatch in report.Mismatches)
                {
                    Say("  " + mismatch);
                }

                break;
        }

        return true;
    }

    private static StoredRoundReport Audit(SqliteDataReader r)
    {
        // checked: GetInt32 would cut a too large number down to one that may look right.
        int Int(int column) => checked((int)r.GetInt64(column));
        var row = new StoredRoundRow(
            r.GetInt64(0),
            unchecked((ulong)r.GetInt64(1)),
            r.GetString(2),
            r.GetInt64(3) == 0,
            r.IsDBNull(4) ? null : r.GetString(4),
            new ReplayResult(
                Int(5), Int(6), Int(7), Int(8), Int(9), Int(10),
                r.IsDBNull(11) ? null : Int(11),
                r.IsDBNull(12) ? null : r.GetInt64(12)),
            new ClientClaims(r.GetString(13), r.GetString(14), Int(15)),
            r.GetString(16));
        return StoredRoundAudit.Verify(
            row, r.GetFieldValue<byte[]>(17), r.IsDBNull(18) ? null : r.GetFieldValue<byte[]>(18));
    }

    private int Report(Totals totals, int wrongEntries)
    {
        Say($"{Text(totals.Ok)} ok, {Text(totals.Failed)} failed, {Text(totals.OldBoard)} from an older board");
        return totals.Failed > 0 || wrongEntries > 0 ? AdminCli.Failed : AdminCli.Done;
    }

    private int Unknown(string what)
    {
        AdminCli.Line(_error, "unknown " + what);
        return AdminCli.UnknownId;
    }

    private void Say(string text) => AdminCli.Line(_output, text);

    private static string Text(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);

    // The SQL given here is constant; every value from outside is a parameter.
    private static SqliteCommand Command(SqliteConnection c, string sql, params (string Name, object? Value)[] values)
    {
        SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in values)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static int Execute(SqliteConnection c, string sql, params (string Name, object? Value)[] values)
    {
        using SqliteCommand command = Command(c, sql, values);
        return command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection c, string sql, params (string Name, object? Value)[] values)
    {
        using SqliteCommand command = Command(c, sql, values);
        return command.ExecuteScalar();
    }

    private static long Count(SqliteConnection c, string sql, long id) => (long)Scalar(c, sql, ("$id", id))!;

    private sealed class Totals
    {
        public int Ok, Failed, OldBoard;
    }
}
