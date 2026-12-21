using System;
using System.Globalization;
using System.IO;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>Each operation owns its connection and returns only after its transaction ends.</summary>
public sealed class RankedStore(RankedDatabase database)
{
    public Admission CheckIn(ulong steamId, DateTimeOffset now)
    {
        using var db = database.Open(readOnly: false);
        using var tx = db.BeginTransaction();
        using var check = db.CreateCommand();
        check.Transaction = tx;
        check.CommandText = """
            INSERT INTO players(steam, first_seen_ms) VALUES ($steam, $now)
            ON CONFLICT(steam) DO UPDATE SET first_seen_ms = excluded.first_seen_ms
            WHERE blocked = 0 AND first_seen_ms IS NULL;
            SELECT blocked FROM players WHERE steam = $steam;
            """;
        check.Parameters.AddWithValue("$steam", steamId.ToString(CultureInfo.InvariantCulture));
        check.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        bool blocked = check.ExecuteScalar() switch
        {
            0L => false,
            1L => true,
            _ => throw new InvalidDataException("Unknown ranked admission state."),
        };

        var admission = new Admission(blocked, blocked ? null : BoardQueries.Best(db, tx, steamId)?.Best);
        tx.Commit();
        return admission;
    }

    public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        var replay = StoredReplay.Pack(record);
        using var db = database.Open(readOnly: false);
        using var tx = db.BeginTransaction();
        long seq = RoundRows.Insert(db, tx, record, finishedUtc, replay);
        var winner = record.Replay.Terminal.State == RoundState.Completed
            ? BoardQueries.Best(db, tx, record.Envelope.SteamId)
            : null;
        var receipt = new SaveReceipt(winner?.Sequence == seq, winner?.Best.Rank);
        tx.Commit();
        return receipt;
    }

    public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds)
    {
        using var db = database.Open(readOnly: true);
        return BoardQueries.Read(db, caller, friendIds);
    }

    public void Probe()
    {
        using var db = database.Open(readOnly: false);
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "UPDATE storage_health SET probe = 1 - probe WHERE id = 1";
        if (command.ExecuteNonQuery() != 1)
        {
            throw new InvalidDataException("Ranked storage probe failed.");
        }

        tx.Commit();
    }
}
