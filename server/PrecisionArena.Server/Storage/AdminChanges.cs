using System;
using System.IO;

namespace PrecisionArena.Server;

/// <summary>Local owner operations on arguments validated by AdminCommand.</summary>
internal sealed class AdminChanges(RankedDatabase database, TextWriter output)
{
    public void Backup(string destination)
    {
        RankedBackup.Create(database, destination);
        output.WriteLine("Backup verified.");
    }

    public int Invalidate(long roundId, string reason) => SaveDecision("""
        UPDATE rounds SET invalidated = 1,
            invalid_reason = CASE WHEN invalidated = 0 THEN $reason ELSE invalid_reason END
        WHERE round_id = $id
        """, roundId, reason);

    public int UndoInvalidation(long roundId) => SaveDecision(
        "UPDATE rounds SET invalidated = 0, invalid_reason = NULL WHERE round_id = $id", roundId);

    public int Block(string steam, string? reason = null) => SaveDecision("""
        INSERT INTO players(steam, blocked, block_reason) VALUES ($id, 1, $reason)
        ON CONFLICT(steam) DO UPDATE SET blocked = 1, block_reason = excluded.block_reason
        """, steam, (object?)reason ?? DBNull.Value);

    public int Unblock(string steam) => SaveDecision(
        "UPDATE players SET blocked = 0, block_reason = NULL WHERE steam = $id", steam);

    private int SaveDecision(string sql, object id, object? reason = null)
    {
        using var db = database.Open(readOnly: false);
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        if (reason is not null)
        {
            command.Parameters.AddWithValue("$reason", reason);
        }

        if (command.ExecuteNonQuery() != 1)
        {
            return 1;
        }

        tx.Commit();
        output.WriteLine("Decision saved.");
        return 0;
    }

    public int Forget(string steam, bool confirm)
    {
        using var lease = confirm ? database.AcquireMaintenance() : null;
        using var db = database.Open(readOnly: !confirm);
        using var tx = db.BeginTransaction(deferred: !confirm);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.Parameters.AddWithValue("$steam", steam);
        command.CommandText = """
            SELECT count(r.round_id), count(a.round_id)
            FROM players p LEFT JOIN rounds r USING(steam) LEFT JOIN replays a USING(round_id)
            WHERE p.steam = $steam GROUP BY p.steam
            """;
        long rounds;
        long replays;
        using (var counts = command.ExecuteReader())
        {
            if (!counts.Read())
            {
                return 1;
            }

            rounds = counts.GetInt64(0);
            replays = counts.GetInt64(1);
        }

        if (confirm)
        {
            // The replay foreign key cascades. No board filter applies to erasure.
            command.CommandText = "DELETE FROM rounds WHERE steam = $steam; DELETE FROM players WHERE steam = $steam";
            if (command.ExecuteNonQuery() != rounds + 1)
            {
                throw new InvalidDataException("Unexpected ranked deletion count.");
            }
        }

        tx.Commit();
        output.WriteLine($"{(confirm ? "erased" : "preview")} players=1 rounds={rounds} replays={replays}");
        return 0;
    }
}
