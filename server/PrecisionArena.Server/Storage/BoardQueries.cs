using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

internal static class BoardQueries
{
    // Use rounds_by_board to seek just the first eligible result per player. A second
    // stored copy of each best would need rebuilding on invalidation, undo and erasure.
    // Rank those winners before filtering Friends, even if the wall clock moved back.
    internal const string Ranking = """
        WITH ranked AS (
            SELECT r.seq, p.steam, r.score, r.misses, r.finished_ms,
                row_number() OVER (ORDER BY r.score DESC, r.misses, r.seq) AS global_rank
            FROM players p CROSS JOIN rounds r ON r.seq = (
                SELECT seq FROM rounds
                WHERE board = $board AND terminal = 'completed' AND invalidated = 0 AND steam = p.steam
                ORDER BY score DESC, misses, seq LIMIT 1
            )
            WHERE p.blocked = 0
        )
        """;

    internal static (long Sequence, BestEntryDto Best)? Best(SqliteConnection db, SqliteTransaction tx, ulong steamId)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $"""
            {Ranking}
            SELECT seq, score, misses, global_rank FROM ranked WHERE steam = $steam
            """;
        command.Parameters.AddWithValue("$board", RankedBoard.CurrentId);
        command.Parameters.AddWithValue("$steam", steamId.ToString(CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), new BestEntryDto
            {
                Score = reader.GetInt32(1),
                Misses = reader.GetInt32(2),
                Rank = reader.GetInt32(3),
            })
            : null;
    }

    internal static BoardSnapshot Read(SqliteConnection db, ulong caller, ulong[]? friendIds)
    {
        using var tx = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.Parameters.AddWithValue("$board", RankedBoard.CurrentId);
        command.Parameters.AddWithValue("$caller", caller.ToString(CultureInfo.InvariantCulture));
        command.CommandText = $"""
            {Ranking}, selection AS (
                SELECT *, {Filter(command, friendIds)} AS selected FROM ranked
            )
            SELECT global_rank, steam, score, misses, finished_ms, selected
            FROM selection WHERE selected OR steam = $caller
            ORDER BY global_rank
            """;

        var entries = new List<BoardRow>();
        BoardRow? own = null;
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var row = new BoardRow(reader.GetInt32(0), ulong.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                    reader.GetInt32(2), reader.GetInt32(3), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)));
                if (row.SteamId == caller)
                {
                    own = row;
                }

                if (reader.GetBoolean(5))
                {
                    entries.Add(row);
                }
            }
        }

        tx.Commit();
        return new BoardSnapshot(RankedBoard.CurrentId, entries.ToArray(), own);
    }

    private static string Filter(SqliteCommand command, ulong[]? friendIds)
    {
        if (friendIds is null)
        {
            command.Parameters.AddWithValue("$maxTop", RankedProtocol.MaxTopEntries);
            return "global_rank <= $maxTop";
        }

        return RankedStore.SteamFilter(command, friendIds.Distinct());
    }
}
