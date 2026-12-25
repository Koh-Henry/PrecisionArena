using System;
using System.IO;

namespace PrecisionArena.Server;

/// <summary>Local owner operations on arguments validated by AdminCommand.</summary>
internal static class AdminChanges
{
    public static int Run(RankedDatabase database, string[] args, TextWriter output)
    {
        if (args is ["backup", var destination])
        {
            RankedBackup.Create(database, destination);
            output.WriteLine("Backup verified.");
            return 0;
        }

        if (args is ["forget", var steam])
        {
            return Forget(database, steam, false, output);
        }

        if (args is ["forget", var target, "--confirm"])
        {
            return Forget(database, target, true, output);
        }

        using var db = database.Open(readOnly: false);
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = args[0] switch
        {
            "invalidate" when args[2] == "--undo" =>
                "UPDATE rounds SET invalidated = 0, invalid_reason = NULL WHERE round_id = $id",
            "invalidate" => """
                UPDATE rounds SET invalidated = 1,
                    invalid_reason = CASE WHEN invalidated = 0 THEN $reason ELSE invalid_reason END
                WHERE round_id = $id
                """,
            "block" => """
                INSERT INTO players(steam, blocked, block_reason) VALUES ($id, 1, $reason)
                ON CONFLICT(steam) DO UPDATE SET blocked = 1, block_reason = excluded.block_reason
                """,
            "unblock" => "UPDATE players SET blocked = 0, block_reason = NULL WHERE steam = $id",
            _ => throw new ArgumentException("Unknown ranked command."),
        };
        command.Parameters.AddWithValue("$id", args[1]);
        if (args is ["block", ..] or ["invalidate", _, not "--undo"])
        {
            command.Parameters.AddWithValue("$reason", args.Length == 3 ? args[2] : DBNull.Value);
        }

        if (command.ExecuteNonQuery() != 1)
        {
            return 1;
        }

        tx.Commit();
        output.WriteLine("Decision saved.");
        return 0;
    }

    private static int Forget(RankedDatabase database, string steam, bool confirm, TextWriter output)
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
