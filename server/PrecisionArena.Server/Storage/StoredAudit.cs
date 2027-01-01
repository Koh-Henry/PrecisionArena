using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

internal static class StoredAudit
{
    internal static IReadOnlyList<string> Check(SqliteConnection db, long roundId) => Check(db, roundId, out _);

    /// <summary>Also returns the unpacked record, or null when the round or its replay can't be read.</summary>
    internal static IReadOnlyList<string> Check(SqliteConnection db, long roundId, out RankedRoundRecord? record)
    {
        record = null;
        // All four rows must exist in the same snapshot. Finish UTC and invalidation belong only to the host.
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT r.steam, r.board, b.rules_hash, b.generator, b.timing, r.build_id, r.protection_status,
                r.protocol_version, r.transport, r.terminal, r.tick, r.abort_reason, r.hits, r.misses,
                r.expired, r.rejected, r.score, r.accuracy_bp, r.median_ticks, r.mean_ticks_x1000,
                r.replay_hash, a.gzip
            FROM rounds r
            JOIN replays a ON a.round_id = r.round_id
            JOIN players p ON p.steam = r.steam
            JOIN boards b ON b.board = r.board
            WHERE r.round_id = $round
            """;
        command.Parameters.AddWithValue("$round", roundId);
        using var row = command.ExecuteReader();
        if (!row.Read())
        {
            return ["missing"];
        }

        try
        {
            record = new StoredReplay((byte[])row["replay_hash"], (byte[])row["gzip"]).Unpack();
        }
        catch (InvalidDataException)
        {
            return ["replay"];
        }

        var errors = new List<string>();
        void Compare(string category, bool matches)
        {
            if (!matches && errors.Count < RankedAudit.MaxMismatches)
            {
                errors.Add(category);
            }
        }

        var envelope = record.Envelope;
        var result = record.Replay.Result;
        Compare("roundId", roundId == envelope.RoundId);
        Compare("steam", (string)row["steam"] == envelope.SteamId.ToString(CultureInfo.InvariantCulture));
        Compare("board", (string)row["board"] == envelope.BoardId);
        Compare("rules", (string)row["rules_hash"] == record.Replay.RulesetHash);
        Compare("generator", (long)row["generator"] == envelope.GeneratorVersion);
        Compare("timing", (long)row["timing"] == envelope.Timing.Version);
        Compare("build", (string)row["build_id"] == envelope.Claims.BuildId);
        Compare("protection", (string)row["protection_status"] == envelope.Claims.ProtectionStatus);
        Compare("protocol", (long)row["protocol_version"] == envelope.Claims.ProtocolVersion);
        Compare("transport", (string)row["transport"] == envelope.Transport);
        Compare("terminal", (string)row["terminal"] == RoundRows.TerminalName(record));
        Compare("tick", (long)row["tick"] == record.Replay.Terminal.Tick);
        Compare("abortReason", row["abort_reason"] as string == envelope.End.AbortReason);
        Compare("hits", (long)row["hits"] == result.Hits);
        Compare("misses", (long)row["misses"] == result.Misses);
        Compare("expired", (long)row["expired"] == result.Expired);
        Compare("rejected", (long)row["rejected"] == result.Rejected);
        Compare("score", (long)row["score"] == result.Score);
        Compare("accuracy", (long)row["accuracy_bp"] == result.AccuracyBasisPoints);
        Compare("median", row["median_ticks"] as long? == result.MedianAcquisitionTicks);
        Compare("mean", row["mean_ticks_x1000"] as long? == result.MeanAcquisitionTicksX1000);
        // Domain mismatches can include values from the record. Only expose the category.
        Compare("rankedAudit", RankedAudit.Verify(record).Passed);
        return errors;
    }
}
