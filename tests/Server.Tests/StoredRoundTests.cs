using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class StoredRoundTests
{
    private const string Aborted = "aborted_in_countdown";
    private const string Completed = "completed_with_charges";
    private static readonly DateTimeOffset Finished = DateTimeOffset.FromUnixTimeMilliseconds(123456789);

    [Fact]
    public void Opaque_claims_survive_audit_without_changing_eligibility_or_breaking_ties()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        var round = RankedFileFixture.Read(Completed);
        string[] claims = ["files_changed", "check_unavailable", "none", "future claim", "checking", "files_match"];
        for (int i = 0; i < claims.Length; i++)
        {
            ulong player = (ulong)(100 - i);
            long id = i + 1;
            var envelope = round.Envelope with
            {
                SteamId = player, RoundId = id,
                Shots = round.Envelope.Shots.Select(s => s with { ClaimedRoundId = id }).ToArray(),
                Claims = round.Envelope.Claims with { ProtectionStatus = claims[i] },
            };
            Assert.False(store.CheckIn(player, Finished).Blocked);
            Assert.Equal(new SaveReceipt(true, i + 1), store.Save(round with { Envelope = envelope }, Finished));
            using var db = file.Database.Open(true);
            Assert.Empty(StoredAudit.Check(db, id));
            Assert.Equal(claims[i], Scalar(db, "SELECT protection_status FROM rounds ORDER BY seq DESC LIMIT 1"));
        }
        var board = store.ReadBoard(100, null);
        Assert.Equal(Enumerable.Range(0, claims.Length).Select(i => (ulong)(100 - i)), board.Entries.Select(e => e.SteamId));
    }

    [Theory]
    [InlineData(Aborted, "aborted", "restart", null, null)]
    [InlineData(Completed, "completed", null, 600L, 600000L)]
    public void Golden_pairs_round_trip_and_audit(
        string name, string terminal, string? reason, long? median, long? mean)
    {
        using var file = new RankedFileFixture();
        var record = RankedFileFixture.Read(name);
        using (var writer = file.Database.Open(false))
        {
            RankedFileFixture.SeedPlayer(writer, record.Envelope.SteamId);
            Assert.Equal(1L, RankedFileFixture.Insert(writer, record, Finished));
        }

        using var db = file.Database.Open(true);
        Assert.Empty(StoredAudit.Check(db, record.Envelope.RoundId));
        using var read = db.CreateCommand();
        read.CommandText = """
            SELECT seq, finished_ms, terminal, abort_reason, median_ticks, mean_ticks_x1000, replay_hash, gzip
            FROM rounds JOIN replays USING (round_id)
            """;
        using var row = read.ExecuteReader();
        Assert.True(row.Read());
        Assert.Equal(1L, row["seq"]);
        Assert.Equal(123456789L, row["finished_ms"]);
        Assert.Equal(terminal, row["terminal"]);
        Assert.Equal(reason, row["abort_reason"] as string);
        Assert.Equal(median, row["median_ticks"] as long?);
        Assert.Equal(mean, row["mean_ticks_x1000"] as long?);
        var packed = new StoredReplay((byte[])row["replay_hash"], (byte[])row["gzip"]);
        string originalJson = RankedRecordSerializer.Serialize(record);
        byte[] canonicalUtf8 = Encoding.UTF8.GetBytes(originalJson);
        Assert.Equal(SHA256.HashData(canonicalUtf8), packed.Hash);
        Assert.Equal(originalJson, RankedRecordSerializer.Serialize(packed.Unpack()));
        Assert.False(row.Read());
    }

    [Fact]
    public void Zero_round_id_unsigned_player_and_exact_ranked_reason_survive_storage()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var round = new RankedRound(new RankedRoundSetup(0, new byte[32], ulong.MaxValue, RankedBoard.CurrentId,
            TimingRules.V1, new ClientClaims("local", "none", 3), [], RankedTransports.Channel), 0);
        round.Abort(RankedAbortReason.SteamInvalid, 1);
        RankedFileFixture.SeedPlayer(db, ulong.MaxValue);
        RankedFileFixture.Insert(db, round.Record, Finished);
        Assert.Equal("18446744073709551615", Scalar(db, "SELECT steam FROM rounds WHERE round_id = 0"));
        Assert.Equal("steamInvalid", Scalar(db, "SELECT abort_reason FROM rounds"));
        Assert.Equal("channel", Scalar(db, "SELECT transport FROM rounds"));
        Assert.Empty(StoredAudit.Check(db, 0));
    }

    [Fact]
    public void Replay_failure_rolls_back_both_rows()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = RankedFileFixture.Read(Aborted);
        RankedFileFixture.SeedPlayer(db, record.Envelope.SteamId);
        Scalar(db, """
            CREATE TEMP TRIGGER reject_replay BEFORE INSERT ON replays
            BEGIN SELECT RAISE(ABORT, 'forced failure'); END
            """);
        var packed = StoredReplay.Pack(record);
        using var tx = db.BeginTransaction();
        var error = Assert.Throws<SqliteException>(() => RoundRows.Insert(db, tx, record, Finished, packed));
        Assert.Equal(19, error.SqliteErrorCode);
        Assert.Equal(1L, Scalar(db, "SELECT count(*) FROM rounds", tx));
        tx.Rollback();
        var roundCount = (long)Scalar(db, "SELECT count(*) FROM rounds")!;
        var replayCount = (long)Scalar(db, "SELECT count(*) FROM replays")!;
        Assert.Equal((0L, 0L), (roundCount, replayCount));
    }

    [Fact]
    public void A_silently_skipped_replay_insert_cannot_commit_a_round_alone()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = RankedFileFixture.Read(Aborted);
        RankedFileFixture.SeedPlayer(db, record.Envelope.SteamId);
        Scalar(db, """
            CREATE TEMP TRIGGER skip_replay BEFORE INSERT ON replays
            BEGIN SELECT RAISE(IGNORE); END
            """);
        Assert.Throws<InvalidDataException>(() => RankedFileFixture.Insert(db, record, Finished));
        Assert.Equal(0L, Scalar(db, "SELECT count(*) FROM rounds"));
    }

    [Fact]
    public void Duplicate_round_id_preserves_first_pair()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var first = SaveGolden(db, Completed);
        var duplicate = RankedFileFixture.Read(Aborted);
        Assert.Throws<SqliteException>(() => RankedFileFixture.Insert(db, duplicate, Finished.AddDays(1)));
        Assert.Equal("completed", Scalar(db, "SELECT terminal FROM rounds"));
        Assert.Empty(StoredAudit.Check(db, first.Envelope.RoundId));
    }

    [Fact]
    public void Insert_refuses_unknown_player_wrong_board_pins_and_disagreeing_terminal()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = RankedFileFixture.Read(Aborted);
        var envelope = record.Envelope;
        void Reject(RankedRoundRecord wrong) =>
            Assert.Throws<InvalidDataException>(() => RankedFileFixture.Insert(db, wrong, Finished));

        Reject(record);
        RankedFileFixture.SeedPlayer(db, envelope.SteamId);
        Reject(record with { Envelope = envelope with { SteamId = 0 } });
        Reject(record with { Envelope = envelope with { BoardId = "wrong" } });
        Reject(record with { Envelope = envelope with { GeneratorVersion = 2 } });
        Reject(record with { Envelope = envelope with { Timing = envelope.Timing with { PingWindow = 1 } } });
        Reject(record with { Envelope = envelope with { End = envelope.End with { Terminal = RoundState.Completed } } });
        Reject(record with { Replay = record.Replay with { RulesetHash = record.Replay.RulesetHash + "extra" } });
        Scalar(db, "UPDATE boards SET rules_hash = rules_hash || 'extra'");
        Reject(record);
        Assert.Equal(0L, Scalar(db, "SELECT count(*) FROM rounds"));
    }

    [Theory]
    [InlineData("DELETE FROM replays")]
    [InlineData("DELETE FROM rounds")]
    [InlineData("UPDATE rounds SET replay_hash = zeroblob(32)")]
    [InlineData("UPDATE boards SET rules_hash = rules_hash || 'extra'")]
    [InlineData("UPDATE boards SET generator = 2")]
    [InlineData("UPDATE boards SET timing = 2")]
    [InlineData("INSERT INTO boards SELECT 'other', rules_hash, generator, timing FROM boards; UPDATE rounds SET board = 'other'")]
    [InlineData("INSERT INTO players(steam) VALUES ('1'); UPDATE rounds SET steam = '1'")]
    [InlineData("UPDATE rounds SET build_id = 'different'")]
    [InlineData("UPDATE rounds SET protection_status = 'unknown'")]
    [InlineData("UPDATE rounds SET protocol_version = 3")]
    [InlineData("UPDATE rounds SET transport = 'channel'")]
    [InlineData("UPDATE rounds SET terminal = 'aborted'")]
    [InlineData("UPDATE rounds SET abort_reason = 'menu'")]
    [InlineData("UPDATE rounds SET tick = tick + 1")]
    [InlineData("UPDATE rounds SET hits = hits + 4294967296")]
    [InlineData("UPDATE rounds SET misses = misses + 1")]
    [InlineData("UPDATE rounds SET expired = expired + 1")]
    [InlineData("UPDATE rounds SET rejected = rejected + 1")]
    [InlineData("UPDATE rounds SET score = score + 1")]
    [InlineData("UPDATE rounds SET accuracy_bp = accuracy_bp + 1")]
    [InlineData("UPDATE rounds SET median_ticks = NULL")]
    [InlineData("UPDATE rounds SET mean_ticks_x1000 = NULL")]
    public void Audit_compares_every_stored_field(string damage)
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = SaveGolden(db, Completed);
        Scalar(db, damage);
        AssertMismatch(db, record);
    }

    [Theory]
    [InlineData("round")]
    [InlineData("end")]
    [InlineData("reason")]
    [InlineData("target")]
    [InlineData("transport")]
    public void Invalidated_countdown_abort_still_requires_consistent_identity_terminal_and_domain_audit(string damage)
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = SaveGolden(db, Aborted);
        Scalar(db, "UPDATE rounds SET finished_ms = 7, invalidated = 1, invalid_reason = 'owner'");
        Assert.Empty(StoredAudit.Check(db, record.Envelope.RoundId));
        var envelope = record.Envelope;
        var target = record.Replay.Targets[0];
        var changed = damage switch
        {
            "round" => record with { Envelope = envelope with { RoundId = 43 } },
            "end" => record with { Envelope = envelope with { End = envelope.End with { Terminal = RoundState.Completed } } },
            "reason" => record with { Replay = record.Replay with { Terminal = record.Replay.Terminal with { AbortReason = AbortReason.Failure } } },
            "target" => record with { Replay = record.Replay with { Targets = [target with { Cx = target.Cx + 1 }] } },
            "transport" => record with { Envelope = envelope with { Transport = envelope.RoundKey } },
            _ => throw new ArgumentException(nameof(damage)),
        };
        ReplaceReplay(db, StoredReplay.Pack(changed));
        AssertMismatch(db, record);
    }

    [Fact]
    public void Canonical_limit_is_inclusive_and_applies_to_compression_and_expansion()
    {
        var record = RankedFileFixture.Read(Aborted);
        var claims = record.Envelope.Claims;
        int overhead = Encoding.UTF8.GetByteCount(RankedRecordSerializer.Serialize(record)) - claims.BuildId.Length;
        RankedRoundRecord WithSize(int bytes) => record with
        {
            Envelope = record.Envelope with { Claims = claims with { BuildId = new string('x', bytes - overhead) } },
        };
        var limit = WithSize(RankedRecordSerializer.MaxBytes);
        Assert.Equal(limit.Envelope.Claims, StoredReplay.Pack(limit).Unpack().Envelope.Claims);
        Assert.Throws<InvalidDataException>(() => StoredReplay.Pack(WithSize(RankedRecordSerializer.MaxBytes + 1)));
    }

    [Theory]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.NoCompression)]
    public void A_single_member_can_use_different_compression_and_header_timestamp(CompressionLevel level)
    {
        string json = RankedRecordSerializer.Serialize(RankedFileFixture.Read(Completed));
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, level, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        byte[] compressed = buffer.ToArray();
        compressed[4] = 1; // MTIME
        var replay = new StoredReplay(SHA256.HashData(bytes), compressed);
        Assert.Equal(json, RankedRecordSerializer.Serialize(replay.Unpack()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_oversized_replay_is_stopped_before_materialization_even_with_a_forged_footer(bool forgeSize)
    {
        byte[] expanded = new byte[RankedRecordSerializer.MaxBytes + 1];
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(expanded);
        }

        byte[] compressed = buffer.ToArray();
        if (forgeSize)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(compressed.AsSpan(^4), 32);
        }

        var replay = new StoredReplay(SHA256.HashData(expanded), compressed);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<InvalidDataException>(replay.Unpack);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // Parsing a fully inflated buffer would also reject it. Check the length guard and its memory bound.
        Assert.Contains("length", error.Message, StringComparison.Ordinal);
        Assert.InRange(allocated, 0, RankedRecordSerializer.MaxBytes - 1);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("repeatedTrailer")]
    [InlineData("partialHeader")]
    [InlineData("partialExtraField")]
    [InlineData("emptyPrefixMember")]
    [InlineData("shortDeflate")]
    [InlineData("checksum")]
    [InlineData("oversized")]
    [InlineData("invalidUtf8")]
    [InlineData("invalidJson")]
    [InlineData("noncanonical")]
    [InlineData("version")]
    public void Damaged_replay_is_rejected_even_with_matching_hash(string damage)
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(false);
        var record = SaveGolden(db, Aborted);
        string json = RankedRecordSerializer.Serialize(record);
        byte[] bytes = damage switch
        {
            "oversized" => new byte[RankedRecordSerializer.MaxBytes + 1],
            "invalidUtf8" => [0xff, 0xfe],
            "invalidJson" => Encoding.UTF8.GetBytes(record.Envelope.RoundKey),
            "noncanonical" => Encoding.UTF8.GetBytes(json + "\n"),
            "version" => Encoding.UTF8.GetBytes(RankedRecordSerializer.Serialize(
                record with { Envelope = record.Envelope with { FormatVersion = 99 } })),
            _ => Encoding.UTF8.GetBytes(json),
        };
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(bytes);
        }

        byte[] compressed = buffer.ToArray();
        if (damage == "truncated")
        {
            compressed = compressed[..^1];
        }
        else if (damage == "trailing")
        {
            compressed = [.. compressed, 0x7f, .. compressed[^4..]];
        }
        else if (damage == "repeatedTrailer")
        {
            compressed = [.. compressed, .. compressed[^8..]];
        }
        else if (damage == "partialHeader")
        {
            compressed = [.. compressed, 0x1f, 0x8b, 0x08, 0, .. compressed[^4..]];
        }
        else if (damage == "partialExtraField")
        {
            // The second header declares 14 extra bytes but only four exist in the blob.
            compressed = [.. compressed, 0x1f, 0x8b, 0x08, 0x04, 0, 0, 0, 0, 0, 0, 14, 0, .. compressed[^4..]];
        }
        else if (damage == "emptyPrefixMember")
        {
            compressed = [0x1f, 0x8b, 0x08, 0, 0, 0, 0, 0, 0, 0xff, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. compressed];
        }
        else if (damage == "shortDeflate")
        {
            compressed = [.. compressed[..^9], .. compressed[^8..]];
        }
        else if (damage == "checksum")
        {
            compressed[^8] ^= 1;
        }

        var broken = new StoredReplay(SHA256.HashData(bytes), compressed);
        ReplaceReplay(db, broken);
        Assert.Throws<InvalidDataException>(broken.Unpack);
        AssertMismatch(db, record);
    }

    private static RankedRoundRecord SaveGolden(SqliteConnection db, string name)
    {
        var record = RankedFileFixture.Read(name);
        RankedFileFixture.SeedPlayer(db, record.Envelope.SteamId);
        RankedFileFixture.Insert(db, record, Finished);
        return record;
    }

    private static void ReplaceReplay(SqliteConnection db, StoredReplay replacement)
    {
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE replays SET gzip = $gzip; UPDATE rounds SET replay_hash = $hash";
        command.Parameters.AddWithValue("$gzip", replacement.Gzip);
        command.Parameters.AddWithValue("$hash", replacement.Hash);
        command.ExecuteNonQuery();
    }

    private static void AssertMismatch(SqliteConnection db, RankedRoundRecord record)
    {
        var errors = StoredAudit.Check(db, record.Envelope.RoundId);
        Assert.InRange(errors.Count, 1, 100);
        Assert.DoesNotContain(errors, e => e.Contains(record.Envelope.RoundKey, StringComparison.Ordinal));
        Assert.All(errors, e => Assert.Matches("^[a-zA-Z_]+$", e));
    }

    private static object? Scalar(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = tx;
        return command.ExecuteScalar();
    }
}
