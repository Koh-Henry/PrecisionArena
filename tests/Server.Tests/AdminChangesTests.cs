using System;
using System.IO;
using System.Runtime.Versioning;
using PrecisionArena.Ranked;
using Xunit;
using static PrecisionArena.Server.Tests.RankedFileFixture;

namespace PrecisionArena.Server.Tests;

public sealed class AdminChangesTests
{
    private static readonly RankedRoundRecord Completed = RankedFileFixture.Read("completed_with_charges");
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void First_reason_and_preemptive_block_survive()
    {
        using var file = new RankedFileFixture();
        using var serving = file.Database.AcquireMaintenance();
        var store = SeedTiedRounds(file);
        Assert.Equal(1, store.ReadBoard(1, null).YourEntry!.Rank);

        Success(file, "invalidate", "0", "first");
        Success(file, "invalidate", "0", "another decision");
        using var db = file.Database.Open(true);
        var reason = Scalar(db, "SELECT invalid_reason FROM rounds WHERE round_id = 0");
        Assert.Equal("first", reason);
        Assert.Equal(2, store.ReadBoard(1, null).YourEntry!.Rank);

        const string quoted = "owner's private reason";
        Success(file, "block", "18446744073709551615", quoted);
        var preLogin = store.CheckIn(ulong.MaxValue, Now);
        Assert.True(preLogin.Blocked);
        Assert.Equal(quoted, Scalar(db, "SELECT block_reason FROM players WHERE first_seen_ms IS NULL"));

        Success(file, "block", "1");
        Success(file, "block", "1");
        Assert.Null(store.ReadBoard(1, null).YourEntry);
        Assert.Empty(store.ReadBoard(2, [1]).Entries);
        var whileBlocked = store.Save(Round(3, 1), Now);
        Assert.Null(whileBlocked.Rank);
        Assert.True(store.CheckIn(1, Now).Blocked);
        Success(file, "unblock", "1");
        Success(file, "unblock", "1");
        var restored = store.CheckIn(1, Now).Best!;
        Assert.Equal(2, restored.Rank);
        Assert.Contains("checked=4 failed=0", Success(file, "verify", "all"));
    }

    [Fact]
    public void Undo_restores_the_first_winner_without_clearing_a_block()
    {
        using var file = new RankedFileFixture();
        var store = SeedTiedRounds(file);
        using var db = file.Database.Open(true);
        const string reason = "SELECT invalid_reason FROM rounds WHERE round_id = 0";

        Assert.Equal(1, store.ReadBoard(1, null).YourEntry!.Rank);
        Success(file, "invalidate", "0", "--undo");
        Assert.Equal(1, store.ReadBoard(1, null).YourEntry!.Rank);
        Assert.Equal(DBNull.Value, Scalar(db, reason));

        string review = new('x', 200);
        Success(file, "invalidate", "0", review);
        Assert.Equal(2, store.ReadBoard(1, null).YourEntry!.Rank);
        Assert.Equal(review, Scalar(db, reason));
        Success(file, "block", "1");
        Success(file, "invalidate", "0", "--undo");
        Success(file, "invalidate", "0", "--undo");
        Assert.Equal(DBNull.Value, Scalar(db, reason));
        Assert.Null(store.ReadBoard(1, null).YourEntry);
        Success(file, "unblock", "1");
        Assert.Equal(1, store.ReadBoard(1, null).YourEntry!.Rank);
        Assert.Contains("checked=3 failed=0", Success(file, "verify", "--all"));
    }

    [Fact]
    public void Reblocking_replaces_or_removes_the_reason_and_unblocking_clears_it()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        using var db = file.Database.Open(true);
        void CheckDecision(bool blocked, object reason)
        {
            Assert.Equal(new Admission(blocked, null), store.CheckIn(1, Now));
            Assert.Equal(reason, Scalar(db, "SELECT block_reason FROM players WHERE steam = '1'"));
        }

        Success(file, "block", "1", "first");
        CheckDecision(true, "first");
        Success(file, "block", "1", "replacement");
        CheckDecision(true, "replacement");
        Success(file, "block", "1");
        CheckDecision(true, DBNull.Value);
        Success(file, "block", "1", "last");
        CheckDecision(true, "last");
        Success(file, "unblock", "1");
        CheckDecision(false, DBNull.Value);
    }

    [Theory]
    [InlineData(".partial")]
    [InlineData(".partial-wal")]
    [InlineData(".partial-shm")]
    [InlineData(".partial-journal")]
    public void Backup_never_claims_existing_staging_files(string suffix)
    {
        using var file = new RankedFileFixture();
        string path = file.DatabasePath + ".bak";
        File.WriteAllText(path + suffix, "leave alone");
        Failure(file, "backup", path);
        Assert.Equal("leave alone", File.ReadAllText(path + suffix));
        Assert.False(File.Exists(path));
    }

    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows())
            {
                Skip = "Unix file permissions are unavailable on Windows.";
            }
        }
    }

    [UnixFact]
    [UnsupportedOSPlatform("windows")]
    public void Unix_database_restores_and_backups_are_private()
    {
        using var file = new RankedFileFixture();
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(owner, File.GetUnixFileMode(file.DatabasePath));
        File.SetUnixFileMode(file.DatabasePath, owner | UnixFileMode.OtherRead);
        file.Database.Initialize();
        using var live = file.Database.Open(false);
        new RankedStore(file.Database).CheckIn(1, Now);
        Success(file, "backup", file.DatabasePath + ".bak");
        foreach (string suffix in new[] { "", "-wal", "-shm", ".bak" })
        {
            Assert.Equal(owner, File.GetUnixFileMode(file.DatabasePath + suffix));
        }
    }

    [Fact]
    public void Malformed_changes_show_usage_before_opening_the_database()
    {
        string[][] malformed =
        [
            ["block"], ["block", "1", ""], ["block", "1", "two", "words"], ["unblock", "1", "reason"],
            ["invalidate"], ["invalidate", "0"], ["invalidate", "0", " \t"], ["invalidate", "0", "two", "words"],
            ["invalidate", "-1", "why"], ["invalidate", "9223372036854775808", "why"], ["invalidate", "0\0", "why"],
            ["invalidate", "0", "--Undo"], ["invalidate", "0", "--undo "], ["invalidate", "0", "--other"],
            ["invalidate", "0", "--undo", "extra"], ["invalidate", "0", "line\nbreak"], ["invalidate", "0", new string('x', 201)],
            ["block", "1", "line\nbreak"], ["block", "1", new string('x', 201)],
            ["forget"], ["forget", "1", "--Confirm"], ["forget", "1", "--confirm", "extra"],
            ["backup"], ["backup", " "], ["backup", "a", "b"],
        ];
        foreach (var args in malformed)
        {
            AssertUsage(args);
        }

        foreach (string id in new[] { "", "0", "-1", "+1", "01", "1 ", " 1", "1\0", "18446744073709551616" })
        {
            AssertUsage("block", id);
            AssertUsage("unblock", id);
            AssertUsage("forget", id);
            AssertUsage("forget", id, "--confirm");
        }
    }

    [Fact]
    public void Missing_targets_are_operational_failures_without_private_values()
    {
        using var file = new RankedFileFixture();
        Failure(file, "invalidate", "9223372036854775807", "private");
        Failure(file, "invalidate", "9223372036854775807", "--undo");
        Failure(file, "unblock", "123456");
        Failure(file, "forget", "123456");
        Failure(file, "forget", "123456", "--confirm");
        Assert.Contains("players=0", Success(file, "stats"));
    }

    [Fact]
    public void Mistyped_source_never_leaves_an_empty_database_lock_or_backup()
    {
        using var file = new RankedFileFixture();
        string typo = file.DatabasePath + ".typo";
        Assert.Equal(1, RunAdmin(typo, "block", "1").Exit);
        Assert.Equal(1, RunAdmin(typo, "forget", "1", "--confirm").Exit);
        Assert.Equal(1, RunAdmin(typo, "backup", typo + ".bak").Exit);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(typo)!, "*.typo*"));
    }

    [Fact]
    public void Forget_can_erase_a_block_without_any_rounds()
    {
        using var file = new RankedFileFixture();
        Success(file, "block", "123456");
        Assert.Contains("players=1 rounds=0 replays=0", Success(file, "forget", "123456"));
        Assert.Contains("players=1 rounds=0 replays=0", Success(file, "forget", "123456", "--confirm"));
        Assert.Equal((0, 0, 0), TargetCounts(file));
    }

    [Fact]
    public void Forget_requires_exclusive_confirm()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(123456, Now);
        store.CheckIn(2, Now);
        store.Save(Round(1, 123456), Now);
        store.Save(Round(2, 123456), Now);
        store.Save(Round(3, 2), Now);
        file.Execute("""
            INSERT INTO boards SELECT 'old', rules_hash, generator + 1, timing FROM boards;
            UPDATE rounds SET board = 'old' WHERE round_id = 1;
            """);
        Success(file, "block", "123456", "private");

        using (file.Database.AcquireMaintenance())
        {
            var (preview, output, error) = RunAdmin(file.DatabasePath, "forget", "123456");
            Assert.Equal(0, preview);
            Assert.Empty(error);
            Assert.Contains("players=1 rounds=2 replays=2", output);
            Assert.DoesNotContain("123456", output);
            Assert.DoesNotContain("private", output);
            var (confirmedWhileServing, result, failure) = RunAdmin(file.DatabasePath, "forget", "123456", "--confirm");
            Assert.Equal(1, confirmedWhileServing);
            Assert.Empty(result);
            Assert.Contains("server", failure);
            Assert.DoesNotContain("123456", failure);
        }

        Assert.Equal(2, RunAdmin(file.DatabasePath, "forget", "123456", "--Confirm").Exit);
        Assert.Equal((1, 2, 2), TargetCounts(file));
        Assert.True(store.CheckIn(123456, Now).Blocked);
        var erased = Success(file, "forget", "123456", "--confirm");
        Assert.Contains("players=1 rounds=2 replays=2", erased);
        var remainingPlayerRoundReplayCounts = TargetCounts(file);
        Assert.Equal((0, 0, 0), remainingPlayerRoundReplayCounts);
        Assert.Equal(2UL, Assert.Single(store.ReadBoard(2, null).Entries).SteamId);
        Assert.Contains("checked=1 failed=0", Success(file, "verify", "all"));
        Assert.Equal(new Admission(false, null), store.CheckIn(123456, Now));
    }

    [Fact]
    public void Live_WAL_backup_reopens_without_sidecars()
    {
        using var file = new RankedFileFixture();
        using var serving = file.Database.AcquireMaintenance();
        var store = new RankedStore(file.Database);
        store.CheckIn(1, Now);
        store.Save(Round(1, 1), Now);
        using var reader = file.Database.Open(true);
        using var snapshot = reader.BeginTransaction(deferred: true);
        using var count = reader.CreateCommand();
        count.Transaction = snapshot;
        count.CommandText = "SELECT count(*) FROM rounds";
        Assert.Equal(1L, count.ExecuteScalar());
        store.Save(Round(2, 1), Now);
        Assert.Equal(1L, count.ExecuteScalar());
        Assert.True(new FileInfo(file.DatabasePath + "-wal").Length > 0);
        var sourceCounts = Success(file, "stats");
        Assert.Contains("replays=2", sourceCounts);

        string backup = file.DatabasePath + " copy.db";
        using var writer = file.Database.Open(false);
        using (var pending = writer.BeginTransaction())
        {
            using var change = writer.CreateCommand();
            change.Transaction = pending;
            change.CommandText = "UPDATE players SET blocked = 1";
            change.ExecuteNonQuery();
            Success(file, "backup", backup);
        }

        Assert.False(File.Exists(backup + "-wal"));
        Assert.False(File.Exists(backup + "-shm"));
        var isolated = Directory.CreateDirectory(file.DatabasePath + ".restore");
        string restored = Path.Combine(isolated.FullName, "ranked.db");
        File.Copy(backup, restored);
        var (verifyExit, verified, error) = RunAdmin(restored, "verify", "all");
        Assert.Equal(0, verifyExit);
        Assert.Contains("checked=2 failed=0", verified);
        Assert.Empty(error);
        var copyCounts = RunAdmin(restored, "stats");
        Assert.Equal(0, copyCounts.Exit);
        Assert.Equal(sourceCounts, copyCounts.Output);
        Assert.Equal(sourceCounts, Success(file, "stats"));
    }

    [Fact]
    public void Backup_refuses_source_aliases_existing_files_and_stale_sidecars()
    {
        using var file = new RankedFileFixture();
        new RankedStore(file.Database).CheckIn(1, Now);
        var original = File.ReadAllBytes(file.DatabasePath);
        string alias = Path.Combine(Path.GetDirectoryName(file.DatabasePath)!, ".", "ranked.db");
        Failure(file, "backup", file.DatabasePath);
        Failure(file, "backup", alias);
        Failure(file, "backup", file.DatabasePath + "-journal");
        Assert.False(File.Exists(file.DatabasePath + "-journal"));
        string backup = file.DatabasePath + ".bak";
        File.WriteAllText(backup, "previous");
        Failure(file, "backup", backup);
        Assert.Equal("previous", File.ReadAllText(backup));
        string other = file.DatabasePath + ".other";
        File.WriteAllText(other + "-wal", "previous");
        Failure(file, "backup", other);
        Assert.False(File.Exists(other));
        Assert.Equal("previous", File.ReadAllText(other + "-wal"));
        Assert.Equal(original, File.ReadAllBytes(file.DatabasePath));
    }

    [Theory]
    [InlineData("UPDATE rounds SET build_id = 'private'")]
    [InlineData("PRAGMA ignore_check_constraints = ON; UPDATE players SET blocked = -1")]
    [InlineData("PRAGMA foreign_keys = OFF; DELETE FROM players")]
    public void Failed_verification_leaves_no_copy_and_preserves_source(string corrupt)
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(1, Now);
        store.Save(Round(1, 1), Now);
        file.Execute(corrupt);
        var original = File.ReadAllBytes(file.DatabasePath);
        string backup = file.DatabasePath + ".bak";
        Failure(file, "backup", backup);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(backup)!, "*.bak*"));
        Assert.Equal(original, File.ReadAllBytes(file.DatabasePath));
    }

    private static RankedRoundRecord Round(long id, ulong player) => WithIdentity(Completed, id, player);

    private static RankedStore SeedTiedRounds(RankedFileFixture file)
    {
        var store = new RankedStore(file.Database);
        store.CheckIn(1, Now);
        store.CheckIn(2, Now);
        store.Save(Round(0, 1), Now);
        store.Save(Round(1, 2), Now);
        store.Save(Round(2, 1), Now);
        return store;
    }

    private static (int, int, int) TargetCounts(RankedFileFixture file)
    {
        using var db = file.Database.Open(true);
        return (Convert.ToInt32(Scalar(db, "SELECT count(*) FROM players WHERE steam = '123456'")),
            Convert.ToInt32(Scalar(db, "SELECT count(*) FROM rounds WHERE steam = '123456'")),
            Convert.ToInt32(Scalar(db, "SELECT count(*) FROM replays WHERE round_id IN (1, 2)")));
    }

    private static void AssertUsage(params string[] args)
    {
        var (exit, output, error) = RunAdmin("", args);
        Assert.Equal(2, exit);
        Assert.Empty(output);
        Assert.Contains("Usage", error);
        Assert.Contains("forget", error);
    }

    private static string Success(RankedFileFixture file, params string[] args)
    {
        var (exit, output, error) = RunAdmin(file.DatabasePath, args);
        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.DoesNotContain("private", output);
        Assert.DoesNotContain("123456", output);
        return output;
    }

    private static void Failure(RankedFileFixture file, params string[] args)
    {
        var (exit, output, error) = RunAdmin(file.DatabasePath, args);
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.NotEmpty(error);
        Assert.DoesNotContain(file.DatabasePath, error);
        Assert.DoesNotContain("private", error);
        Assert.DoesNotContain("123456", error);
        Assert.DoesNotContain(Completed.Envelope.RoundKey, error);
    }
}
