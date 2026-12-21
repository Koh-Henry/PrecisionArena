using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

internal static class AdminInspection
{
    internal static int Stats(string databasePath, TextWriter output)
    {
        using var db = new RankedDatabase(databasePath).Open(readOnly: true);
        using var command = db.CreateCommand();
        command.CommandText = $"""
            {BoardQueries.Ranking}
            SELECT (SELECT count(*) FROM players),
                (SELECT count(*) FROM players WHERE blocked = 1),
                count(*) FILTER (WHERE terminal = 'completed'),
                count(*) FILTER (WHERE terminal = 'aborted'),
                count(*) FILTER (WHERE invalidated = 1),
                (SELECT count(*) FROM replays),
                (SELECT count(*) FROM ranked)
            FROM rounds
            """;
        command.Parameters.AddWithValue("$board", RankedBoard.CurrentId);
        using var counts = command.ExecuteReader();
        counts.Read();
        output.WriteLine($"players={counts.GetInt64(0)} blocked={counts.GetInt64(1)} " +
            $"completed={counts.GetInt64(2)} aborted={counts.GetInt64(3)} invalidated={counts.GetInt64(4)} " +
            $"replays={counts.GetInt64(5)} eligible={counts.GetInt64(6)}");
        return 0;
    }

    internal static int Verify(string databasePath, long? roundId, TextWriter output, TextWriter error)
    {
        using var db = new RankedDatabase(databasePath).Open(readOnly: true);
        IEnumerable<long> ids = roundId is long single ? [single] : AllRoundIds(db);
        long inspected = 0;
        long failed = 0;
        foreach (long id in ids)
        {
            var mismatches = StoredAudit.Check(db, id);
            inspected++;
            if (mismatches.Count > 0)
            {
                failed++;
                error.WriteLine($"round={id} mismatches={string.Join(',', mismatches)}");
            }
        }

        output.WriteLine($"checked={inspected} failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static IEnumerable<long> AllRoundIds(SqliteConnection db)
    {
        // Keep the ID reader open so each audit sees the same snapshot, including unpaired rows.
        using var command = db.CreateCommand();
        command.CommandText = "SELECT round_id FROM rounds UNION SELECT round_id FROM replays ORDER BY round_id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            yield return reader.GetInt64(0);
        }
    }
}
