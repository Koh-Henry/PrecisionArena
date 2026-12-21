using System;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

internal static class RoundRows
{
    /// <summary>The caller packs before opening the transaction and rolls it back on either insert failure.</summary>
    internal static long Insert(SqliteConnection db, SqliteTransaction tx, RankedRoundRecord record,
        DateTimeOffset finishedUtc, StoredReplay replay)
    {
        var envelope = record.Envelope;
        var result = record.Replay.Result;
        if (envelope.SteamId == 0 || envelope.FormatVersion != RankedEnvelope.CurrentFormatVersion
            || !RankedTransports.IsKnown(envelope.Transport) || envelope.BoardId != RankedBoard.CurrentId
            || envelope.GeneratorVersion != RankedTargetSource.GeneratorVersion || envelope.Timing != TimingRules.V1
            || record.Replay.RulesetHash != RankedRound.RulesHash || record.Replay.Ruleset != Ruleset.ChaosClickV1)
        {
            throw new InvalidDataException("Invalid ranked identity or pins.");
        }

        string terminal = TerminalName(record) ?? throw new InvalidDataException("Inconsistent ranked terminal.");
        using var round = db.CreateCommand();
        round.Transaction = tx;
        round.CommandText = """
            INSERT INTO rounds(round_id, steam, board, finished_ms, terminal, tick, abort_reason,
                hits, misses, expired, rejected, score, accuracy_bp, median_ticks, mean_ticks_x1000,
                build_id, protection_status, protocol_version, transport, replay_hash)
            SELECT $round, p.steam, b.board, $finished, $terminal, $tick, $reason,
                $hits, $misses, $expired, $rejected, $score, $accuracy, $median, $mean,
                $build, $protection, $protocol, $transport, $hash
            FROM players p JOIN boards b ON b.board = $board
            WHERE p.steam = $steam AND b.rules_hash = $rules AND b.generator = $generator AND b.timing = $timing
            RETURNING seq
            """;
        var values = round.Parameters;
        values.AddWithValue("$round", envelope.RoundId);
        values.AddWithValue("$steam", envelope.SteamId.ToString(CultureInfo.InvariantCulture));
        values.AddWithValue("$board", envelope.BoardId);
        values.AddWithValue("$rules", record.Replay.RulesetHash);
        values.AddWithValue("$generator", envelope.GeneratorVersion);
        values.AddWithValue("$timing", envelope.Timing.Version);
        values.AddWithValue("$finished", finishedUtc.ToUnixTimeMilliseconds());
        values.AddWithValue("$terminal", terminal);
        values.AddWithValue("$tick", record.Replay.Terminal.Tick);
        values.AddWithValue("$reason", (object?)envelope.End.AbortReason ?? DBNull.Value);
        values.AddWithValue("$hits", result.Hits);
        values.AddWithValue("$misses", result.Misses);
        values.AddWithValue("$expired", result.Expired);
        values.AddWithValue("$rejected", result.Rejected);
        values.AddWithValue("$score", result.Score);
        values.AddWithValue("$accuracy", result.AccuracyBasisPoints);
        values.AddWithValue("$median", (object?)result.MedianAcquisitionTicks ?? DBNull.Value);
        values.AddWithValue("$mean", (object?)result.MeanAcquisitionTicksX1000 ?? DBNull.Value);
        values.AddWithValue("$build", envelope.Claims.BuildId);
        values.AddWithValue("$protection", envelope.Claims.ProtectionStatus);
        values.AddWithValue("$protocol", envelope.Claims.ProtocolVersion);
        values.AddWithValue("$transport", envelope.Transport);
        values.AddWithValue("$hash", replay.Hash);
        if (round.ExecuteScalar() is not long seq)
        {
            throw new InvalidDataException("Unknown ranked player or board pins.");
        }

        using var archive = db.CreateCommand();
        archive.Transaction = tx;
        archive.CommandText = "INSERT INTO replays(round_id, gzip) VALUES ($round, $gzip)";
        archive.Parameters.AddWithValue("$round", envelope.RoundId);
        archive.Parameters.AddWithValue("$gzip", replay.Gzip);
        if (archive.ExecuteNonQuery() != 1)
        {
            throw new InvalidDataException("Ranked replay was not inserted.");
        }

        return seq;
    }

    // Several exact ranked reasons map to the simulation's single Failure reason.
    internal static string? TerminalName(RankedRoundRecord record)
    {
        var end = record.Envelope.End;
        var terminal = record.Replay.Terminal;
        if (end.Terminal != terminal.State)
        {
            return null;
        }

        return terminal.State switch
        {
            RoundState.Completed when end.AbortReason is null && terminal.AbortReason is null => "completed",
            RoundState.Aborted when Array.Exists(Enum.GetValues<RankedAbortReason>(),
                reason => RankedRound.Name(reason) == end.AbortReason
                    && RankedRound.ToSimulation(reason) == terminal.AbortReason) => "aborted",
            _ => null,
        };
    }
}
