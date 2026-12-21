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
    // Filter only after computing global ranks. The sequence breaks ties even if the clock moves back.
    internal const string Ranking = """
        WITH candidates AS (
            SELECT r.seq, r.steam, r.score, r.misses, r.finished_ms,
                row_number() OVER (PARTITION BY r.steam ORDER BY r.score DESC, r.misses, r.seq) AS pick
            FROM rounds r JOIN players p ON p.steam = r.steam
            WHERE r.board = $board AND r.terminal = 'completed' AND r.invalidated = 0 AND p.blocked = 0
        ), ranked AS (
            SELECT *, row_number() OVER (ORDER BY score DESC, misses, seq) AS global_rank
            FROM candidates WHERE pick = 1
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

        if (friendIds.Length == 0)
        {
            return "0";
        }

        var names = new List<string>();
        foreach (ulong id in friendIds.Distinct())
        {
            string name = "$friend" + names.Count.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(name, id.ToString(CultureInfo.InvariantCulture));
            names.Add(name);
        }

        return $"steam IN ({string.Join(", ", names)})";
    }
}
