using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Data.Sqlite;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>
/// The players, rounds and board in SQLite (spec "The database"). Writes share one connection, which also keeps the WAL
/// from being folded away between reads. Each read opens its own, so no read waits for a save.
/// </summary>
public sealed class SqliteRoundStore : IRoundStore, IDisposable
{
    private const string InsertRoundSql = """
        INSERT INTO rounds(round_id, player_id, board_id, status, abort_reason, score, hits, misses, expired, rejected,
          accuracy_bp, median_acq_ticks, mean_acq_x1000, build_id, protection_status, protocol_version, transport,
          replay_sha256, ended_utc)
        VALUES($round, $player, $board, $status, $abort, $score, $hits, $misses, $expired, $rejected,
          $accuracy, $median, $mean, $build, $protection, $protocol, $transport, $sha, $now)
        RETURNING seq
        """;

    private readonly RankedDatabase _database;
    private readonly TimeProvider _time;
    private readonly Lock _writeGate = new();
    private readonly SqliteConnection _write;

    public SqliteRoundStore(RankedDatabase database, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
        _time = time ?? TimeProvider.System;
        _write = database.Connect();
    }

    /// <summary>Creates the player on first sign-in.</summary>
    public PlayerSignIn SignIn(ulong steamId)
    {
        if (Find(steamId) is not { } player)
        {
            lock (_writeGate)
            {
                // Another connection of the same player may have been first.
                using SqliteCommand insert = Command(
                    _write, "INSERT INTO players(steam_id, first_seen_utc) VALUES($steam, $now) ON CONFLICT(steam_id) DO NOTHING",
                    ("$steam", unchecked((long)steamId)), ("$now", Now()));
                insert.ExecuteNonQuery();
            }

            player = Find(steamId) ?? throw new InvalidOperationException("The player was removed during sign-in.");
        }

        if (player.Blocked)
        {
            return new PlayerSignIn(player.Id, true, null);
        }

        using SqliteConnection c = _database.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: true); // so the best and its rank agree
        LeaderboardEntryDto? own = ReadOwn(c, RankedBoard.CurrentId, player.Id);
        return new PlayerSignIn(
            player.Id, false, own is null ? null : new BestEntryDto { Score = own.Score, Misses = own.Misses, Rank = own.Rank });
    }

    /// <summary>Stores a round and its replay, and the board entry it improves, all or nothing.</summary>
    public SavedRound Save(long playerId, RankedRoundRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        // Before the transaction: up to ~20 ms for the largest rounds.
        PackedReplay packed = StoredReplay.Pack(record);
        var row = StoredRoundRow.From(record);
        long now = Now();
        lock (_writeGate)
        {
            using SqliteTransaction t = _write.BeginTransaction(deferred: false);
            long seq = InsertRound(playerId, row, packed.Sha256, now);
            using (SqliteCommand replay = Command(
                _write, "INSERT INTO replays(seq, gzip_json) VALUES($seq, $gzip)", ("$seq", seq), ("$gzip", packed.Gzip)))
            {
                replay.ExecuteNonQuery();
            }

            bool improved = row.Completed && UpsertBoard(row, playerId, seq, now) > 0;
            LeaderboardEntryDto? own = row.Completed ? ReadOwn(_write, row.BoardId, playerId) : null;
            t.Commit();

            // No entry of a blocked player is visible, their own included.
            return own is null ? new SavedRound(false, null) : new SavedRound(improved, own.Rank);
        }
    }

    public BoardPage Top(string boardId, long playerId, int offset, int count)
    {
        using SqliteConnection c = _database.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: true); // so the page and the own entry agree
        var entries = new List<LeaderboardEntryDto>();
        using (SqliteCommand command = Command(c, BoardSql.Top, ("$board", boardId), ("$count", count), ("$offset", offset)))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                // The order has no ties, because seq is unique.
                entries.Add(Entry(reader, offset + entries.Count + 1, first: 0));
            }
        }

        return new BoardPage(entries, ReadOwn(c, boardId, playerId));
    }

    public BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds)
    {
        ArgumentNullException.ThrowIfNull(steamIds);
        string ids = JsonSerializer.Serialize(steamIds.Select(id => unchecked((long)id)));
        using SqliteConnection c = _database.Connect();
        using SqliteTransaction t = c.BeginTransaction(deferred: true);
        var entries = new List<LeaderboardEntryDto>();
        using (SqliteCommand command = Command(c, BoardSql.Friends, ("$board", boardId), ("$ids", ids)))
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                entries.Add(Entry(reader, reader.GetInt32(0), first: 1));
            }
        }

        return new BoardPage(entries, ReadOwn(c, boardId, playerId));
    }

    /// <summary>Whether each of these players is blocked; a forgotten id is absent.</summary>
    public IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds)
    {
        ArgumentNullException.ThrowIfNull(playerIds);
        using SqliteConnection c = _database.Connect();
        using SqliteCommand command = Command(
            c, "SELECT id, blocked FROM players WHERE id IN (SELECT value FROM json_each($ids))",
            ("$ids", JsonSerializer.Serialize(playerIds)));
        using SqliteDataReader reader = command.ExecuteReader();
        var blocked = new Dictionary<long, bool>();
        while (reader.Read())
        {
            blocked[reader.GetInt64(0)] = reader.GetBoolean(1);
        }

        return blocked;
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            _write.Dispose();
        }
    }

    // CreateCommand joins the connection's open transaction, so these run inside it.
    private static SqliteCommand Command(SqliteConnection c, string sql, params (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    // Reads the columns steam_id, score, misses, achieved_utc, starting at first.
    private static LeaderboardEntryDto Entry(SqliteDataReader reader, int rank, int first) => new()
    {
        Rank = rank,
        SteamId = unchecked((ulong)reader.GetInt64(first)),
        Score = reader.GetInt32(first + 1),
        Misses = reader.GetInt32(first + 2),
        AchievedUtcMs = reader.GetInt64(first + 3),
    };

    /// <summary>The player's entry with its rank, or null without one or when they are blocked.</summary>
    private static LeaderboardEntryDto? ReadOwn(SqliteConnection c, string boardId, long playerId)
    {
        using SqliteCommand own = Command(c, BoardSql.Own, ("$board", boardId), ("$player", playerId));
        using SqliteDataReader reader = own.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        LeaderboardEntryDto entry = Entry(reader, rank: 0, first: 0);
        using SqliteCommand rank = Command(
            c, BoardSql.Rank, ("$board", boardId), ("$score", entry.Score), ("$misses", entry.Misses), ("$seq", reader.GetInt64(4)));
        return entry with { Rank = checked((int)(long)rank.ExecuteScalar()!) };
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private (long Id, bool Blocked)? Find(ulong steamId)
    {
        using SqliteConnection c = _database.Connect();
        using SqliteCommand command = Command(
            c, "SELECT id, blocked FROM players WHERE steam_id = $steam", ("$steam", unchecked((long)steamId)));
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetBoolean(1)) : null;
    }

    private long InsertRound(long playerId, StoredRoundRow row, byte[] sha256, long now)
    {
        using SqliteCommand command = Command(
            _write, InsertRoundSql,
            ("$round", row.RoundId), ("$player", playerId), ("$board", row.BoardId), ("$status", row.Completed ? 0 : 1),
            ("$abort", row.AbortReason), ("$score", row.Result.Score), ("$hits", row.Result.Hits), ("$misses", row.Result.Misses),
            ("$expired", row.Result.Expired), ("$rejected", row.Result.Rejected),
            ("$accuracy", row.Result.AccuracyBasisPoints), ("$median", row.Result.MedianAcquisitionTicks),
            ("$mean", row.Result.MeanAcquisitionTicksX1000), ("$build", row.Claims.BuildId),
            ("$protection", row.Claims.ProtectionStatus), ("$protocol", row.Claims.ProtocolVersion),
            ("$transport", row.Transport), ("$sha", sha256), ("$now", now));
        return (long)command.ExecuteScalar()!;
    }

    private int UpsertBoard(StoredRoundRow row, long playerId, long seq, long now)
    {
        using SqliteCommand command = Command(
            _write, BoardSql.Upsert,
            ("$board", row.BoardId), ("$player", playerId), ("$score", row.Result.Score), ("$misses", row.Result.Misses),
            ("$seq", seq), ("$now", now));
        return command.ExecuteNonQuery();
    }
}
