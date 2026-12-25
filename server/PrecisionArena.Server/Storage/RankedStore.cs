using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>Each operation owns its connection and returns only after its transaction ends.</summary>
public sealed class RankedStore(RankedDatabase database) : IRoundStore
{
    private readonly Action<SqliteTransaction> _commitSave = static tx => tx.Commit();

    internal RankedStore(RankedDatabase database, Action<SqliteTransaction> commitSave) : this(database) =>
        _commitSave = commitSave;

    public Admission CheckIn(ulong steamId, DateTimeOffset now) => CheckIn(steamId, now, static () => true)!;

    public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit)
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
        // This is the admission decision for first_seen_ms. On a lost sign-in disposal rolls back the
        // tentative upsert. A later loss can still suppress the welcome after the commit.
        if (!canAdmit())
        {
            return null;
        }

        tx.Commit();
        return admission;
    }

    public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        var replay = StoredReplay.Pack(record);
        SaveReceipt? committed = null;
        bool unconfirmed = false;
        try
        {
            using var db = database.Open(readOnly: false);
            using var tx = db.BeginTransaction();
            long seq = RoundRows.Insert(db, tx, record, finishedUtc, replay);
            var winner = record.Replay.Terminal.State == RoundState.Completed
                ? BoardQueries.Best(db, tx, record.Envelope.SteamId)
                : null;
            var receipt = new SaveReceipt(winner?.Sequence == seq, winner?.Best.Rank);
            try
            {
                _commitSave(tx);
            }
            catch
            {
                // A thrown commit may have reached disk. Only a successful rollback proves otherwise.
                unconfirmed = true;
                tx.Rollback();
                unconfirmed = false;
                throw;
            }

            committed = receipt;
        }
        catch (Exception) when (unconfirmed)
        {
            throw new SaveUnconfirmedException();
        }
        catch (Exception) when (committed is not null)
        {
            // A disposal failure cannot undo a confirmed commit.
        }

        return committed;
    }

    public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds)
    {
        using var db = database.Open(readOnly: true);
        return BoardQueries.Read(db, caller, friendIds);
    }

    internal long AvailableFreeBytes() => database.AvailableFreeBytes();

    internal HashSet<ulong> ReadBlocks(IEnumerable<ulong> players)
    {
        using var db = database.Open(readOnly: true);
        using var command = db.CreateCommand();
        command.CommandText = $"SELECT steam FROM players WHERE blocked = 1 AND {SteamFilter(command, players)}";
        using var rows = command.ExecuteReader();
        var blocked = new HashSet<ulong>();
        while (rows.Read())
        {
            blocked.Add(ulong.Parse(rows.GetString(0), CultureInfo.InvariantCulture));
        }

        return blocked;
    }

    internal static string SteamFilter(SqliteCommand command, IEnumerable<ulong> players)
    {
        var names = new List<string>();
        foreach (ulong id in players)
        {
            string name = "$steam" + names.Count.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(name, id.ToString(CultureInfo.InvariantCulture));
            names.Add(name);
        }

        return names.Count == 0 ? "0" : $"steam IN ({string.Join(", ", names)})";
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
