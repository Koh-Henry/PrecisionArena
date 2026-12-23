using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class StoredRoundTests
{
    private static readonly RankedRoundRecord Completed = RankedScenarios.CompletedWithCharges();

    private static StoredRoundReport Verify(RankedRoundRecord record, Func<StoredRoundRow, StoredRoundRow>? change = null)
    {
        PackedReplay packed = StoredReplay.Pack(record);
        var row = StoredRoundRow.From(record);
        return StoredRoundAudit.Verify(change?.Invoke(row) ?? row, packed.Sha256, packed.Gzip);
    }

    /// <summary>Verifies bytes that carry their own correct hash, as a row written by a faulty or hostile writer would.</summary>
    private static StoredRoundReport VerifyBytes(byte[] json) =>
        StoredRoundAudit.Verify(StoredRoundRow.From(Completed), SHA256.HashData(json), Gzip(json));

    private static byte[] Gzip(byte[] bytes)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        return packed.ToArray();
    }

    [Theory]
    [InlineData("completed"), InlineData("sparseCompleted"), InlineData("abortedInCountdown"), InlineData("abortedMidRound"), InlineData("withRejections")]
    public void Every_scenario_verifies_after_storage(string name)
    {
        StoredRoundReport report = Verify(RankedScenarios.Get(name));
        Assert.Empty(report.Mismatches);
        Assert.Equal(StoredRoundVerdict.Ok, report.Verdict);
    }

    public static TheoryData<string, Func<StoredRoundRow, StoredRoundRow>> RowChanges => new()
    {
        { "row.roundId", r => r with { RoundId = r.RoundId ^ 1 } },
        { "row.steamId", r => r with { SteamId = r.SteamId + 1 } },
        { "row.boardId", r => r with { BoardId = "other" } },
        { "row.status", r => r with { Completed = false } },
        { "row.abortReason", r => r with { AbortReason = "menu" } },
        { "row.hits", r => r with { Result = r.Result with { Hits = r.Result.Hits + 1 } } },
        { "row.misses", r => r with { Result = r.Result with { Misses = r.Result.Misses + 1 } } },
        { "row.expired", r => r with { Result = r.Result with { Expired = r.Result.Expired + 1 } } },
        { "row.rejected", r => r with { Result = r.Result with { Rejected = r.Result.Rejected + 1 } } },
        { "row.score", r => r with { Result = r.Result with { Score = r.Result.Score + 100 } } },
        { "row.accuracy", r => r with { Result = r.Result with { AccuracyBasisPoints = r.Result.AccuracyBasisPoints + 1 } } },
        { "row.median", r => r with { Result = r.Result with { MedianAcquisitionTicks = null } } },
        { "row.mean", r => r with { Result = r.Result with { MeanAcquisitionTicksX1000 = null } } },
        { "row.claims", r => r with { Claims = r.Claims with { BuildId = "other" } } },
        { "row.transport", r => r with { Transport = r.Transport == "wss" ? "channel" : "wss" } },
    };

    [Theory, MemberData(nameof(RowChanges))]
    public void A_changed_row_is_caught(string field, Func<StoredRoundRow, StoredRoundRow> change)
    {
        StoredRoundReport report = Verify(Completed, change);
        Assert.Equal(StoredRoundVerdict.Failed, report.Verdict);
        Assert.Contains(report.Mismatches, m => m.StartsWith(field, StringComparison.Ordinal));
    }

    [Fact]
    public void The_mismatch_list_is_capped_with_the_row_first()
    {
        var wrongKey = Completed with { Envelope = Completed.Envelope with { RoundKey = new string('0', 64) } };
        StoredRoundReport report = Verify(wrongKey, r => r with { SteamId = r.SteamId + 1 });
        Assert.Equal(RankedAudit.MaxMismatches, report.Mismatches.Count);
        Assert.StartsWith("row.steamId", report.Mismatches[0]);
    }

    [Fact]
    public void A_wrong_hash_a_missing_replay_and_bad_gzip_are_caught()
    {
        PackedReplay p = StoredReplay.Pack(Completed);
        var row = StoredRoundRow.From(Completed);
        Assert.Equal(["replay: hash does not match"], StoredRoundAudit.Verify(row, new byte[32], p.Gzip).Mismatches);
        Assert.Equal(["replay: missing"], StoredRoundAudit.Verify(row, p.Sha256, null).Mismatches);
        Assert.StartsWith("replay: unreadable: InvalidDataException: ", Assert.Single(StoredRoundAudit.Verify(row, p.Sha256, [1, 2, 3]).Mismatches));
    }

    [Fact]
    public void A_replay_that_unpacks_past_the_limit_is_refused_early()
    {
        byte[] bomb = Gzip(new byte[2 * RankedRecordSerializer.MaxBytes]);
        bomb[^8] ^= 0xff; // the checksum at the very end: only a reader that gets there trips over it
        Assert.Throws<InvalidDataException>(() => new GZipStream(new MemoryStream(bomb), CompressionMode.Decompress).CopyTo(Stream.Null));

        var refused = Assert.Throws<InvalidDataException>(() => StoredReplay.Unpack(bomb));
        Assert.Contains("past the limit", refused.Message);
    }

    [Fact]
    public void A_replay_cut_in_the_middle_fails()
    {
        PackedReplay p = StoredReplay.Pack(Completed);
        StoredRoundReport report = StoredRoundAudit.Verify(StoredRoundRow.From(Completed), p.Sha256, p.Gzip[..(p.Gzip.Length / 2)]);
        Assert.Equal(StoredRoundVerdict.Failed, report.Verdict);
    }

    [Fact]
    public void A_mismatch_with_null_says_null()
    {
        StoredRoundReport report = Verify(Completed, r => r with { AbortReason = "menu" });
        Assert.Equal(["row.abortReason: expected null, got menu"], report.Mismatches);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"replay\":null,\"envelope\":null}")]
    [InlineData("{\"\\ud800\":1}")]
    public void Stored_bytes_that_are_no_record_are_reported_not_thrown(string json)
    {
        StoredRoundReport report = VerifyBytes(Encoding.UTF8.GetBytes(json));
        Assert.Equal(StoredRoundVerdict.Failed, report.Verdict);
        Assert.StartsWith("replay: unreadable", Assert.Single(report.Mismatches));
    }

    [Fact]
    public void Bytes_that_are_not_the_canonical_form_are_caught()
    {
        var report = VerifyBytes(Encoding.UTF8.GetBytes(RankedRecordSerializer.Serialize(Completed) + "\n"));
        Assert.Equal(["replay: not in canonical form"], report.Mismatches);
    }

    [Fact]
    public void An_envelope_end_that_disagrees_with_the_replay_is_caught()
    {
        var aborted = RankedScenarios.AbortedMidRound();
        // connectionLost maps to Failure in the simulation; restart maps to itself.
        string other = aborted.Envelope.End.AbortReason == "connectionLost" ? "restart" : "connectionLost";
        var changed = aborted with { Envelope = aborted.Envelope with { End = aborted.Envelope.End with { AbortReason = other } } };
        Assert.Contains(Verify(changed).Mismatches, m => m.StartsWith("envelope.end.abortReason", StringComparison.Ordinal));
    }

    [Fact]
    public void An_abort_name_on_a_completed_round_is_caught()
    {
        var changed = Completed with { Envelope = Completed.Envelope with { End = Completed.Envelope.End with { AbortReason = "nonsense" } } };
        Assert.Contains(Verify(changed).Mismatches, m => m.StartsWith("envelope.end.abortReason", StringComparison.Ordinal));
    }

    [Fact]
    public void An_envelope_terminal_that_disagrees_with_the_replay_is_caught()
    {
        var changed = Completed with { Envelope = Completed.Envelope with { End = Completed.Envelope.End with { Terminal = RoundState.Aborted } } };
        Assert.Contains(Verify(changed).Mismatches, m => m.StartsWith("envelope.end.terminal", StringComparison.Ordinal));
    }

    [Fact]
    public void A_round_from_an_older_board_is_reported_as_such()
    {
        var old = Completed with { Envelope = Completed.Envelope with { BoardId = "chaos_click_v1/0123456789abcdef/g1/t1" } };
        Assert.Equal(StoredRoundVerdict.OldBoard, Verify(old).Verdict);
    }
}
