using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>What a stored round's row says. The board reads the row, so verify checks it against the replay.</summary>
public sealed record StoredRoundRow(
    long RoundId, ulong SteamId, string BoardId, bool Completed, string? AbortReason,
    ReplayResult Result, ClientClaims Claims, string Transport)
{
    public static StoredRoundRow From(RankedRoundRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RankedEnvelope e = record.Envelope;
        return new StoredRoundRow(
            e.RoundId, e.SteamId, e.BoardId, e.End.Terminal == RoundState.Completed, e.End.AbortReason,
            record.Replay.Result, e.Claims, e.Transport);
    }
}

public enum StoredRoundVerdict { Ok, Failed, OldBoard }

public sealed record StoredRoundReport(StoredRoundVerdict Verdict, IReadOnlyList<string> Mismatches);

/// <summary>Checks a stored round: its bytes against their hash, its row and envelope against its replay, then the replay.</summary>
public static class StoredRoundAudit
{
    /// <summary>Never throws. <paramref name="gzip"/> is null when the round has no stored replay.</summary>
    public static StoredRoundReport Verify(StoredRoundRow row, byte[] sha256, byte[]? gzip)
    {
        var mismatches = new List<string>();
        bool oldBoard = false;
        try
        {
            if (gzip is null)
            {
                return Failed("replay: missing");
            }

            byte[] json = StoredReplay.Unpack(gzip);
            if (!SHA256.HashData(json).AsSpan().SequenceEqual(sha256))
            {
                return Failed("replay: hash does not match");
            }

            RankedRoundRecord record = RankedRecordSerializer.Deserialize(Encoding.UTF8.GetString(json));
            if (!Encoding.UTF8.GetBytes(RankedRecordSerializer.Serialize(record)).AsSpan().SequenceEqual(json))
            {
                mismatches.Add("replay: not in canonical form");
            }

            CompareRow(StoredRoundRow.From(record), row, mismatches);
            CompareEnd(record.Envelope.End, record.Replay.Terminal, mismatches);

            // RankedAudit pins the current rules, so it can't judge a round played under older ones.
            oldBoard = mismatches.Count == 0 && record.Envelope.BoardId != RankedBoard.CurrentId;
            if (!oldBoard)
            {
                mismatches.AddRange(RankedAudit.Verify(record).Mismatches);
            }
        }
        // Stored data may be corrupt in ways no list of exception types covers, and one bad round must not stop a run.
        catch (Exception ex)
        {
            mismatches.Add($"replay: unreadable: {ex.GetType().Name}: {ex.Message}");
        }

        if (mismatches.Count > RankedAudit.MaxMismatches)
        {
            mismatches.RemoveRange(RankedAudit.MaxMismatches, mismatches.Count - RankedAudit.MaxMismatches);
        }

        StoredRoundVerdict verdict = mismatches.Count > 0 ? StoredRoundVerdict.Failed
            : oldBoard ? StoredRoundVerdict.OldBoard
            : StoredRoundVerdict.Ok;
        return new StoredRoundReport(verdict, mismatches);
    }

    private static StoredRoundReport Failed(string mismatch) => new(StoredRoundVerdict.Failed, new[] { mismatch });

    private static void CompareRow(StoredRoundRow expected, StoredRoundRow actual, List<string> m)
    {
        Check(m, "row.roundId", expected.RoundId, actual.RoundId);
        Check(m, "row.steamId", expected.SteamId, actual.SteamId);
        Check(m, "row.boardId", expected.BoardId, actual.BoardId);
        Check(m, "row.status", Status(expected), Status(actual));
        Check(m, "row.abortReason", expected.AbortReason, actual.AbortReason);
        Check(m, "row.hits", expected.Result.Hits, actual.Result.Hits);
        Check(m, "row.misses", expected.Result.Misses, actual.Result.Misses);
        Check(m, "row.expired", expected.Result.Expired, actual.Result.Expired);
        Check(m, "row.rejected", expected.Result.Rejected, actual.Result.Rejected);
        Check(m, "row.score", expected.Result.Score, actual.Result.Score);
        Check(m, "row.accuracy", expected.Result.AccuracyBasisPoints, actual.Result.AccuracyBasisPoints);
        Check(m, "row.median", expected.Result.MedianAcquisitionTicks, actual.Result.MedianAcquisitionTicks);
        Check(m, "row.mean", expected.Result.MeanAcquisitionTicksX1000, actual.Result.MeanAcquisitionTicksX1000);
        Check(m, "row.claims", expected.Claims, actual.Claims);
        Check(m, "row.transport", expected.Transport, actual.Transport);
    }

    private static string Status(StoredRoundRow row) => row.Completed ? "completed" : "aborted";

    /// <summary>The times aren't compared: the envelope counts microseconds and the replay counts ticks.</summary>
    private static void CompareEnd(RankedEndRecord end, ReplayTerminal terminal, List<string> m)
    {
        Check(m, "envelope.end.terminal", terminal.State, end.Terminal);

        AbortReason? mapped = end.AbortReason is null ? null : SimulationReason(end.AbortReason);
        if ((end.AbortReason is null) != (terminal.AbortReason is null) || mapped != terminal.AbortReason)
        {
            m.Add($"envelope.end.abortReason: {end.AbortReason ?? "null"} does not match the replay's {terminal.AbortReason?.ToString() ?? "null"}");
        }
    }

    /// <summary>The simulation's reason for an envelope's exact abort name, or null when the name is unknown. Several names share Failure.</summary>
    private static AbortReason? SimulationReason(string name)
    {
        foreach (RankedAbortReason reason in Enum.GetValues<RankedAbortReason>())
        {
            if (RankedRound.Name(reason) == name)
            {
                return RankedRound.ToSimulation(reason);
            }
        }

        return null;
    }

    private static void Check<T>(List<string> m, string name, T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            m.Add($"{name}: expected {Format(expected)}, got {Format(actual)}");
        }
    }

    // Convert.ToString gives an empty string for null.
    private static string Format<T>(T value) => value is null ? "null" : Convert.ToString(value, CultureInfo.InvariantCulture)!;
}
