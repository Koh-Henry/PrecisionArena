using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class AdminCliTests
{
    private const long CompletedId = 42;
    private const long AbortedId = 43;

    [Theory]
    [InlineData]
    [InlineData("nope")]
    [InlineData("block")]
    [InlineData("block", "abc")]
    [InlineData("block", "0")]
    [InlineData("block", "-5")]
    [InlineData("invalidate", "1")]
    [InlineData("invalidate", "x", "why")]
    [InlineData("verify")]
    [InlineData("verify", "--every")]
    [InlineData("backup")]
    [InlineData("backup", "")]
    [InlineData("stats", "extra")]
    [InlineData("unblock", "5", "extra")]
    [InlineData("forget", "5", "--no")]
    [InlineData("block", "5", "")]
    [InlineData("block", "5", "two\nlines")]
    public void Bad_arguments_print_the_usage_and_exit_2(params string[] args) => AssertUsage(args);

    [Fact]
    public void A_reason_over_200_characters_is_refused_and_200_is_taken()
    {
        AssertUsage("block", "5", new string('r', 201));
        AssertUsage("invalidate", "1", new string('r', 201));

        using var store = new Store();
        Assert.Equal(AdminCli.Done, store.Run("block", "5", new string('r', 200)).Code);
    }

    [Fact]
    public void A_missing_database_exits_4_and_is_not_created()
    {
        using var folder = new TempFolder();
        var (code, _, error) = Run(folder.File("r.db"), "stats");

        Assert.Equal(AdminCli.NoDatabase, code);
        Assert.Contains("no database", error, StringComparison.Ordinal);
        Assert.False(File.Exists(folder.File("r.db")));
    }

    [Fact]
    public void Every_command_names_the_database_on_stderr()
    {
        using var store = new Store();
        store.Add(StoreRecords.Genuine());
        foreach (string[] args in EveryCommand(store))
        {
            Assert.Contains("database: " + store.Path, store.Run(args).Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Verify_passes_good_rounds_and_names_bad_ones()
    {
        using var store = new Store();
        store.AddGenuine();

        var (code, output, _) = store.Run("verify", "--all");
        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("2 ok, 0 failed, 0 from an older board", output, StringComparison.Ordinal);
        Assert.Equal(AdminCli.Done, store.Run("verify", "43").Code);

        store.Sql("UPDATE rounds SET score=score+100 WHERE round_id=42");

        (code, output, _) = store.Run("verify", "--all");
        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("round 42: failed", output, StringComparison.Ordinal);
        Assert.Contains("  row.score:", output, StringComparison.Ordinal);
        Assert.Contains("1 ok, 1 failed, 0 from an older board", output, StringComparison.Ordinal);
        Assert.Equal(AdminCli.Failed, store.Run("verify", "42").Code);
    }

    [Fact]
    public void Verify_reports_a_missing_replay_and_a_number_too_big_and_goes_on()
    {
        using var store = new Store();
        store.AddGenuine();
        store.Sql("DELETE FROM replays WHERE seq=(SELECT seq FROM rounds WHERE round_id=42)");
        store.Sql("UPDATE rounds SET hits=4294967296 WHERE round_id=43");

        var (code, output, _) = store.Run("verify", "--all");

        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("replay: missing", output, StringComparison.Ordinal);
        Assert.Contains("round 43: failed", output, StringComparison.Ordinal);
        Assert.Contains("0 ok, 2 failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_fails_an_oversized_gzip_and_goes_on()
    {
        using var store = new Store();
        store.AddGenuine();
        var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(new byte[RankedRecordSerializer.MaxBytes + 1]);
        }

        store.Sql("UPDATE replays SET gzip_json=$p0 WHERE seq=(SELECT seq FROM rounds WHERE round_id=42)", packed.ToArray());

        var (code, output, _) = store.Run("verify", "--all");

        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("unpacks past the limit", output, StringComparison.Ordinal);
        Assert.Contains("1 ok, 1 failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_all_finds_a_wrong_board_entry_and_a_missing_one()
    {
        using var store = new Store();
        store.AddGenuine();

        store.Sql("UPDATE boards SET score=score+1");
        var (code, output, _) = store.Run("verify", "--all");
        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("board entry of 76561198000000001", output, StringComparison.Ordinal);

        store.Sql("DELETE FROM boards");
        (code, output, _) = store.Run("verify", "--all");
        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("board entry of 76561198000000001", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_one_unknown_round_exits_3()
    {
        using var store = new Store();
        Assert.Equal(AdminCli.UnknownId, store.Run("verify", "7").Code);
        Assert.Equal(AdminCli.UnknownId, store.Run("invalidate", "7", "why").Code);
    }

    [Fact]
    public void Invalidate_moves_the_player_to_their_next_best_round()
    {
        using var store = new Store();
        long best = store.Add(StoreRecords.Completed(5, 900, 0));
        store.Add(StoreRecords.Completed(5, 800, 0));

        Assert.Equal(AdminCli.Done, store.Run("invalidate", Text(best), "cheated").Code);
        Assert.Equal(800L, store.Scalar("SELECT score FROM boards"));
        Assert.Equal(AdminCli.Done, store.Run("invalidate", Text(best), "other reason").Code);
        Assert.Equal("cheated", store.Scalar("SELECT invalid_reason FROM rounds WHERE invalidated=1"));
    }

    [Fact]
    public void Invalidating_the_only_round_removes_the_player_from_the_board()
    {
        using var store = new Store();
        long only = store.Add(StoreRecords.Completed(5, 900, 0));
        store.Add(StoreRecords.Completed(6, 100, 0));

        Assert.Equal(AdminCli.Done, store.Run("invalidate", Text(only), "cheated").Code);

        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM boards"));
        Assert.Equal(100L, store.Scalar("SELECT score FROM boards"));
    }

    [Fact]
    public void Undo_restores_the_round_and_the_entry()
    {
        using var store = new Store();
        long best = store.Add(StoreRecords.Completed(5, 900, 0));
        store.Add(StoreRecords.Completed(5, 800, 0));
        store.Run("invalidate", Text(best), "cheated");

        Assert.Equal(AdminCli.Done, store.Run("invalidate", Text(best), "--undo").Code);
        Assert.Equal(AdminCli.Done, store.Run("invalidate", Text(best), "--undo").Code);

        Assert.Equal(900L, store.Scalar("SELECT score FROM boards"));
        Assert.Equal(0L, store.Scalar("SELECT COUNT(*) FROM rounds WHERE invalidated=1 OR invalid_reason IS NOT NULL"));
    }

    [Fact]
    public void Block_works_for_a_player_never_seen_and_unblock_removes_them_again()
    {
        using var store = new Store();

        Assert.Equal(AdminCli.Done, store.Run("block", "5", "first").Code);
        Assert.Equal(AdminCli.Done, store.Run("block", "5", "second").Code);
        Assert.Equal("first", store.Scalar("SELECT block_reason FROM players WHERE steam_id=5 AND blocked=1"));

        Assert.Equal(AdminCli.Done, store.Run("unblock", "5").Code);
        Assert.Equal(0L, store.Scalar("SELECT COUNT(*) FROM players"));
        Assert.Equal(AdminCli.UnknownId, store.Run("unblock", "5").Code);
    }

    [Fact]
    public void Block_hides_a_player_and_unblock_brings_the_entry_back()
    {
        using var store = new Store();
        store.Add(StoreRecords.Completed(5, 900, 0));
        const string Visible = "SELECT COUNT(*) FROM boards b JOIN players p ON p.id=b.player_id WHERE p.blocked=0";

        Assert.Equal(AdminCli.Done, store.Run("block", "5").Code);
        Assert.Equal(0L, store.Scalar(Visible));

        Assert.Equal(AdminCli.Done, store.Run("unblock", "5").Code);
        Assert.Equal(AdminCli.Done, store.Run("unblock", "5").Code);
        Assert.Equal(1L, store.Scalar(Visible));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players WHERE blocked=0 AND block_reason IS NULL"));
    }

    [Fact]
    public void Forget_without_yes_changes_nothing_and_exits_2()
    {
        using var store = new Store();
        store.Add(StoreRecords.Completed(5, 900, 0));
        store.Add(StoreRecords.Aborted(5));

        var (code, output, _) = store.Run("forget", "5");

        Assert.Equal(AdminCli.Usage, code);
        Assert.Contains("2 rounds, 2 replays, 1 board entries", output, StringComparison.Ordinal);
        Assert.Equal(2L, store.Scalar("SELECT COUNT(*) FROM rounds"));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players"));
        Assert.Equal(AdminCli.UnknownId, store.Run("forget", "6").Code);
        Assert.Equal(AdminCli.UnknownId, store.Run("forget", "6", "--yes").Code);
    }

    [Fact]
    public void Forget_leaves_no_trace_in_the_files()
    {
        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        RankedRoundRecord record = StoreRecords.Genuine();
        store.Add(record);
        store.Add(StoreRecords.Completed(5, 900, 0));
        PackedReplay replay = StoredReplay.Pack(record);
        byte[] steam = BitConverter.GetBytes(record.Envelope.SteamId);
        Array.Reverse(steam); // SQLite stores integers big-endian
        // A slice, because a replay larger than a page is split; past the gzip header every file shares.
        byte[][] traces = [steam, replay.Gzip[16..48], replay.Sha256];
        Assert.All(traces, trace => Assert.True(store.FilesHold(trace)));

        Assert.Equal(AdminCli.Done, store.Run("forget", Text(record.Envelope.SteamId), "--yes").Code);

        Assert.All(traces, trace => Assert.False(store.FilesHold(trace)));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM rounds"));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players"));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM replays"));
    }

    [Fact]
    public void Forget_that_could_not_empty_the_log_is_finished_by_running_it_again()
    {
        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        RankedRoundRecord record = StoreRecords.Genuine();
        store.Add(record);
        PackedReplay replay = StoredReplay.Pack(record);
        byte[] steam = BitConverter.GetBytes(record.Envelope.SteamId);
        Array.Reverse(steam);
        byte[][] traces = [steam, replay.Gzip[16..48], replay.Sha256];
        string[] args = ["forget", Text(record.Envelope.SteamId), "--yes"];
        var error = new StringWriter();

        using (SqliteTransaction reading = server.BeginTransaction(deferred: true))
        {
            using SqliteCommand read = server.CreateCommand();
            read.CommandText = "SELECT COUNT(*) FROM rounds";
            read.ExecuteScalar();

            Assert.Equal(AdminCli.Failed, AdminCli.Run(args, store.Path, new StringWriter(), error, TimeSpan.Zero));
        }

        Assert.Contains("run the same command again", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("stopping the server first", error.ToString(), StringComparison.Ordinal);
        Assert.Contains(traces, store.FilesHold);

        var (again, output, _) = store.Run(args);

        Assert.Equal(AdminCli.UnknownId, again);
        Assert.Contains("the log file is empty", output, StringComparison.Ordinal);
        Assert.All(traces, trace => Assert.False(store.FilesHold(trace)));
    }

    [Fact]
    public void Forgetting_an_unknown_player_says_when_the_log_cannot_be_emptied()
    {
        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        using SqliteTransaction reading = server.BeginTransaction(deferred: true);
        using SqliteCommand read = server.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM rounds";
        read.ExecuteScalar();
        store.Add(StoreRecords.Completed(6, 900, 0)); // the log now holds more than the reader has seen
        var output = new StringWriter();
        var error = new StringWriter();

        int code = AdminCli.Run(["forget", "5", "--yes"], store.Path, output, error, TimeSpan.Zero);

        Assert.Equal(AdminCli.UnknownId, code);
        Assert.Contains("run the same command again", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("the log file is empty", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_all_prints_board_mismatches_with_no_read_open()
    {
        using var store = new Store();
        store.AddGenuine();
        store.Sql("UPDATE boards SET score=score+1");
        var busy = new List<long>();
        var output = new WatchedWriter(line =>
        {
            if (line.StartsWith("board entry", StringComparison.Ordinal))
            {
                // A pager may stop here for minutes: the log must still be free to be emptied.
                store.Sql("INSERT INTO players(steam_id) VALUES(9)");
                busy.Add((long)store.Scalar("PRAGMA wal_checkpoint(TRUNCATE)")!);
            }
        });

        AdminCli.Run(["verify", "--all"], store.Path, output, new StringWriter());

        Assert.Equal([0L], busy);
    }

    [Fact]
    public void Rounds_saved_by_the_servers_store_verify_clean()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(path));
        RankedRoundRecord record = StoreRecords.Genuine();
        server.Save(server.SignIn(record.Envelope.SteamId).PlayerId, record);

        var (code, output, _) = Run(path, "verify", "--all");

        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("1 ok, 0 failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Unblock_keeps_a_player_who_has_signed_in()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(path));
        long id = server.SignIn(5).PlayerId;

        Assert.Equal(AdminCli.Done, Run(path, "block", "5").Code);
        Assert.Equal(AdminCli.Done, Run(path, "unblock", "5").Code);

        PlayerSignIn again = server.SignIn(5);
        Assert.Equal((id, false), (again.PlayerId, again.Blocked));
    }

    [Fact]
    public void A_forgotten_blocked_player_still_cannot_sign_in_and_has_a_new_id()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(path));
        long id = server.SignIn(5).PlayerId;
        server.Save(id, StoreRecords.Completed(5, 900, 0));
        Run(path, "block", "5");

        Assert.Equal(AdminCli.Done, Run(path, "forget", "5", "--yes").Code);

        PlayerSignIn again = server.SignIn(5);
        Assert.True(again.Blocked);
        Assert.NotEqual(id, again.PlayerId);
    }

    [Fact]
    public void Verify_all_reports_a_board_entry_left_behind_by_an_invalidated_round()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        RankedDatabase database = RankedDatabase.OpenForServer(path);
        using var server = new SqliteRoundStore(database);
        RankedRoundRecord record = StoreRecords.Genuine();
        server.Save(server.SignIn(record.Envelope.SteamId).PlayerId, record);
        using (SqliteConnection c = database.Connect())
        {
            // By hand, because invalidate would take the entry with it.
            using SqliteCommand flag = c.CreateCommand();
            flag.CommandText = "UPDATE rounds SET invalidated=1";
            flag.ExecuteNonQuery();
        }

        var (code, output, _) = Run(path, "verify", "--all");

        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("board entry of 76561198000000001", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Forget_over_several_batches_leaves_no_trace()
    {
        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        RankedRoundRecord record = StoreRecords.Genuine();
        store.Add(record);
        ulong steamId = record.Envelope.SteamId;
        for (int i = 0; i < 4; i++)
        {
            store.Add(StoreRecords.Completed(steamId, 100 + i, 0));
        }

        PackedReplay replay = StoredReplay.Pack(record);
        byte[] steam = BitConverter.GetBytes(steamId);
        Array.Reverse(steam);
        byte[][] traces = [steam, replay.Gzip[16..48], replay.Sha256];
        int pauses = 0;

        var taken = Stopwatch.StartNew();

        var (code, output, _) = Forget(store.Path, steamId, () => pauses++);

        // Without the pause a save waiting for the lock may never get in between two batches.
        Assert.True(taken.Elapsed >= pauses * AdminDatabase.BatchPause, $"{taken.Elapsed} for {pauses} pauses");
        // A shorter pause could end before a waiting save tries its lock again: SQLite retries every 150 ms.
        Assert.True(AdminDatabase.BatchPause > TimeSpan.FromMilliseconds(150), $"{AdminDatabase.BatchPause}");

        Assert.Equal(AdminCli.Done, code);
        Assert.Equal(2, pauses); // 5 rounds in batches of 2
        Assert.Contains("deleted 5 rounds, 5 replays,", output, StringComparison.Ordinal);
        Assert.Equal(0L, store.Scalar("SELECT (SELECT COUNT(*) FROM players) + (SELECT COUNT(*) FROM rounds)"));
        Assert.All(traces, trace => Assert.False(store.FilesHold(trace)));
    }

    [Fact]
    public void Another_players_save_gets_in_between_batches()
    {
        using var store = new Store();
        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(store.Path));
        AddRounds(store, 5, 4);
        long other = server.SignIn(6).PlayerId;
        int saved = 0;

        var (code, _, _) = Forget(store.Path, 5, () =>
        {
            server.Save(other, StoreRecords.Completed(6, 700, 0));
            saved++;
        });

        Assert.Equal(AdminCli.Done, code);
        Assert.Equal(1, saved);
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM rounds"));
        Assert.Equal(700L, store.Scalar("SELECT score FROM boards"));
    }

    [Fact]
    public void A_round_saved_for_the_forgotten_player_between_batches_is_deleted_too()
    {
        using var store = new Store();
        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(store.Path));
        AddRounds(store, 5, 4);
        long id = server.SignIn(5).PlayerId;
        bool saved = false;

        var (code, output, _) = Forget(store.Path, 5, () =>
        {
            if (!saved)
            {
                saved = true;
                server.Save(id, StoreRecords.Completed(5, 999, 0)); // puts a board entry back
            }
        });

        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("deleted 5 rounds, 5 replays, 2 board entries", output, StringComparison.Ordinal);
        Assert.Equal(0L, store.Scalar(
            "SELECT (SELECT COUNT(*) FROM players) + (SELECT COUNT(*) FROM rounds) + (SELECT COUNT(*) FROM boards)"));
    }

    [Fact]
    public void A_player_blocked_between_batches_stays_blocked()
    {
        using var store = new Store();
        AddRounds(store, 5, 4);

        var (code, output, _) = Forget(store.Path, 5, () => store.Run("block", "5", "cheated"));

        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("the block stays", output, StringComparison.Ordinal);
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players WHERE blocked=1 AND block_reason IS NULL"));
        Assert.Equal(0L, store.Scalar("SELECT COUNT(*) FROM rounds"));
    }

    [Fact]
    public void An_interrupted_forget_is_finished_by_running_it_again()
    {
        using var store = new Store();
        AddRounds(store, 5, 5);

        var (code, _, error) = Forget(store.Path, 5, () => throw new IOException("stopped"));

        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("2 rounds deleted so far: run the same command again", error, StringComparison.Ordinal);
        Assert.Equal(3L, store.Scalar("SELECT COUNT(*) FROM rounds"));
        Assert.Equal(0L, store.Scalar("SELECT COUNT(*) FROM boards"));
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players"));

        Assert.Equal(AdminCli.Done, store.Run("forget", "5", "--yes").Code);
        Assert.Equal(0L, store.Scalar("SELECT (SELECT COUNT(*) FROM players) + (SELECT COUNT(*) FROM rounds)"));
    }

    [Fact]
    public void Forget_stops_quietly_when_another_forget_removed_the_player()
    {
        using var store = new Store();
        AddRounds(store, 5, 5);

        using var server = new SqliteRoundStore(RankedDatabase.OpenForServer(store.Path));
        long old = server.SignIn(5).PlayerId;
        long back = 0;

        var (code, output, _) = Forget(store.Path, 5, () =>
        {
            store.Run("forget", "5", "--yes");
            back = server.SignIn(5).PlayerId;
            server.Save(back, StoreRecords.Completed(5, 700, 0));
        });

        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("deleted 2 rounds, 2 replays,", output, StringComparison.Ordinal);
        // The player who came back is a new one, and the old forget leaves them alone.
        Assert.NotEqual(old, back);
        Assert.Equal(back, store.Scalar("SELECT id FROM players"));
        Assert.Equal(700L, store.Scalar("SELECT score FROM rounds"));
        Assert.Equal(700L, store.Scalar("SELECT score FROM boards"));
    }

    [Fact]
    public void A_log_that_fails_to_empty_says_to_run_the_command_again()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // the failure is made with a Unix file mode
        }

        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        store.Add(StoreRecords.Completed(6, 900, 0)); // something in the log to copy into the database
        // A copy, because SQLite would reuse a writable handle this process already has on the original.
        string path = store.Folder.File("readonly.db");
        File.Copy(store.Path, path);
        File.Copy(store.Path + "-wal", path + "-wal");
        File.SetUnixFileMode(path, UnixFileMode.UserRead);
        try
        {
            var (code, _, error) = Run(path, "forget", "5", "--yes");

            Assert.Equal(AdminCli.Failed, code);
            Assert.Contains("fix the error below, then run the same command again", error, StringComparison.Ordinal);
            Assert.DoesNotContain("stopping the server", error, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void Forgetting_a_blocked_player_keeps_only_the_block()
    {
        using var store = new Store();
        store.Add(StoreRecords.Completed(5, 900, 0));
        store.Run("block", "5", "cheated");
        long oldId = (long)store.Scalar("SELECT id FROM players")!;

        Assert.Equal(AdminCli.Done, store.Run("forget", "5", "--yes").Code);

        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players"));
        Assert.Equal(1L, store.Scalar(
            "SELECT COUNT(*) FROM players WHERE steam_id=5 AND blocked=1 AND block_reason IS NULL AND first_seen_utc IS NULL"));
        Assert.NotEqual(oldId, (long)store.Scalar("SELECT id FROM players")!);
        Assert.Equal(0L, store.Scalar("SELECT COUNT(*) FROM rounds"));
        Assert.Equal(AdminCli.Done, store.Run("forget", "5", "--yes").Code);
        Assert.Equal(1L, store.Scalar("SELECT COUNT(*) FROM players WHERE blocked=1"));
    }

    [Fact]
    public void Backup_is_a_whole_private_copy_and_never_overwrites()
    {
        using var store = new Store();
        using SqliteConnection server = RankedDatabase.OpenForServer(store.Path).Connect();
        store.AddGenuine();
        string target = store.Folder.File("copy.db");

        Assert.Equal(AdminCli.Done, store.Run("backup", target).Code);

        using (SqliteConnection copy = RankedDatabase.OpenForAdmin(target).Connect())
        {
            using SqliteCommand command = copy.CreateCommand();
            command.CommandText = "SELECT (SELECT COUNT(*) FROM players)*100 + (SELECT COUNT(*) FROM rounds)*10 + (SELECT COUNT(*) FROM boards)";
            Assert.Equal(121L, command.ExecuteScalar());
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(target));
        }

        Assert.Empty(Directory.GetFiles(store.Folder.Path, "*.partial*"));
        Assert.Empty(Directory.GetFiles(store.Folder.Path, "copy.db-*"));

        byte[] before = File.ReadAllBytes(target);
        Assert.Equal(AdminCli.Failed, store.Run("backup", target).Code);
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal(AdminCli.Failed, store.Run("backup", store.Path).Code);
    }

    [Fact]
    public void Backup_leaves_a_partial_it_did_not_make()
    {
        using var store = new Store();
        string target = store.Folder.File("copy.db");
        File.WriteAllText(target + ".partial", "someone else's");

        Assert.Equal(AdminCli.Failed, store.Run("backup", target).Code);

        Assert.Equal("someone else's", File.ReadAllText(target + ".partial"));
        Assert.False(File.Exists(target));
        Assert.Equal(AdminCli.Failed, store.Run("backup", store.Folder.File("no/such/folder.db")).Code);
    }

    [Fact]
    public void Stats_prints_counts_and_no_steam_id()
    {
        using var store = new Store();
        store.AddGenuine();
        store.Run("block", "76561198000000009");
        store.Run("invalidate", "42", "why");

        var (code, output, _) = store.Run("stats");

        Assert.Equal(AdminCli.Done, code);
        Assert.Contains("rounds: 1 completed, 1 aborted, 1 invalidated", output, StringComparison.Ordinal);
        Assert.Contains("players: 2, 1 blocked", output, StringComparison.Ordinal);
        Assert.Matches(@"database bytes: \d+", output);
        Assert.Matches(@"log bytes: \d+", output);
        Assert.Matches(@"free disk bytes: \d+", output);
        Assert.DoesNotContain("7656119", output, StringComparison.Ordinal);
    }

    [Fact]
    public void No_output_holds_a_round_key()
    {
        using var store = new Store();
        store.AddGenuine();
        string key = StoreRecords.Genuine().Envelope.RoundKey;
        var all = new List<string>();

        foreach (string[] args in EveryCommand(store))
        {
            var (_, output, error) = store.Run(args);
            all.Add(output + error);
        }

        store.AddGenuine();
        store.Sql("UPDATE rounds SET score=score+1, hits=hits+1, build_id='x'");
        all.Add(store.Run("verify", "--all").Output);

        Assert.Contains("failed", all[^1], StringComparison.Ordinal);
        Assert.All(all, text => Assert.DoesNotContain(key, text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Stored_text_is_printed_without_control_characters()
    {
        using var store = new Store();
        store.AddGenuine();
        store.Sql("UPDATE rounds SET build_id=char(27) || '[2J' || char(10) || printf('%.*c', 5000, 'z') WHERE round_id=42");

        string output = store.Run("verify", "--all").Output;

        Assert.Contains("?[2J?zzz", output, StringComparison.Ordinal);
        string[] lines = output.Split(Environment.NewLine);
        Assert.All(lines, line => Assert.DoesNotContain(line, char.IsControl));
        Assert.All(lines, line => Assert.True(line.Length <= 500));
    }

    [Fact]
    public void A_database_error_exits_1_with_its_message()
    {
        using var store = new Store();
        store.Sql("DROP TABLE boards");

        var (code, _, error) = store.Run("verify", "--all");

        Assert.Equal(AdminCli.Failed, code);
        Assert.Contains("boards", error, StringComparison.Ordinal);
    }

    private static void AssertUsage(params string[] args)
    {
        using var folder = new TempFolder();
        var (code, output, error) = Run(folder.File("r.db"), args);

        Assert.Equal(AdminCli.Usage, code);
        Assert.Contains("usage:", error, StringComparison.Ordinal);
        Assert.Empty(output);
    }

    private static IEnumerable<string[]> EveryCommand(Store store) =>
    [
        ["verify", "42"], ["verify", "--all"], ["invalidate", "42", "why"], ["invalidate", "42", "--undo"],
        ["block", "76561198000000001", "why"], ["unblock", "76561198000000001"], ["forget", "76561198000000001"],
        ["backup", store.Folder.File("every.db")], ["stats"], ["forget", "76561198000000001", "--yes"],
    ];

    private static void AddRounds(Store store, ulong steamId, int count)
    {
        for (int i = 0; i < count; i++)
        {
            store.Add(StoreRecords.Completed(steamId, 100 + i, 0));
        }
    }

    /// <summary><c>forget --yes</c> in batches of 2 rounds.</summary>
    private static (int Code, string Output, string Error) Forget(string path, ulong steamId, Action betweenBatches)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = AdminCli.Run(
            ["forget", Text(steamId), "--yes"], path, output, error, TimeSpan.Zero, forgetBatch: 2, betweenBatches);
        return (code, output.ToString(), error.ToString());
    }

    private static string Text(IFormattable value) => value.ToString(null, CultureInfo.InvariantCulture);

    private static (int Code, string Output, string Error) Run(string path, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = AdminCli.Run(args, path, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class WatchedWriter(Action<string> written) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            written(value ?? string.Empty);
            base.WriteLine(value);
        }
    }

    /// <summary>A database in its own folder, filled the way the server's store fills it.</summary>
    private sealed class Store : IDisposable
    {
        private readonly RankedDatabase _db;
        private long _endedUtc = 1_700_000_000_000;

        public Store()
        {
            Path = Folder.File("r.db");
            _db = RankedDatabase.OpenForServer(Path);
        }

        public TempFolder Folder { get; } = new();

        public string Path { get; }

        public void Dispose() => Folder.Dispose();

        public (int Code, string Output, string Error) Run(params string[] args) => AdminCliTests.Run(Path, args);

        /// <summary>Both fixtures, which share a round id, so the aborted one gets another.</summary>
        public void AddGenuine()
        {
            if ((long)Scalar("SELECT COUNT(*) FROM rounds")! > 0)
            {
                return;
            }

            RankedRoundRecord aborted = StoreRecords.Genuine(completed: false);
            aborted = aborted with { Envelope = aborted.Envelope with { RoundId = AbortedId } };
            Assert.Empty(RankedAudit.Verify(aborted).Mismatches);
            Assert.Equal(CompletedId, Add(StoreRecords.Genuine()));
            Add(aborted);
        }

        public long Add(RankedRoundRecord record)
        {
            StoredRoundRow row = StoredRoundRow.From(record);
            PackedReplay replay = StoredReplay.Pack(record);
            long now = ++_endedUtc;
            long steam = unchecked((long)row.SteamId);
            Sql("INSERT INTO players(steam_id, first_seen_utc) VALUES($p0, $p1) ON CONFLICT(steam_id) DO NOTHING", steam, now);
            long player = (long)Scalar("SELECT id FROM players WHERE steam_id=$p0", steam)!;
            long seq = (long)Scalar(
                """
                INSERT INTO rounds(round_id, player_id, board_id, status, abort_reason, score, hits, misses, expired, rejected,
                  accuracy_bp, median_acq_ticks, mean_acq_x1000, build_id, protection_status, protocol_version, transport,
                  replay_sha256, ended_utc)
                VALUES($p0, $p1, $p2, $p3, $p4, $p5, $p6, $p7, $p8, $p9, $p10, $p11, $p12, $p13, $p14, $p15, $p16, $p17, $p18)
                RETURNING seq
                """,
                row.RoundId, player, row.BoardId, row.Completed ? 0 : 1, row.AbortReason, row.Result.Score, row.Result.Hits,
                row.Result.Misses, row.Result.Expired, row.Result.Rejected, row.Result.AccuracyBasisPoints,
                row.Result.MedianAcquisitionTicks, row.Result.MeanAcquisitionTicksX1000, row.Claims.BuildId,
                row.Claims.ProtectionStatus, row.Claims.ProtocolVersion, row.Transport, replay.Sha256, now)!;
            Sql("INSERT INTO replays(seq, gzip_json) VALUES($p0, $p1)", seq, replay.Gzip);
            if (row.Completed)
            {
                using SqliteConnection c = _db.Connect();
                using SqliteCommand upsert = c.CreateCommand();
                upsert.CommandText = BoardSql.Upsert;
                upsert.Parameters.AddWithValue("$board", row.BoardId);
                upsert.Parameters.AddWithValue("$player", player);
                upsert.Parameters.AddWithValue("$score", row.Result.Score);
                upsert.Parameters.AddWithValue("$misses", row.Result.Misses);
                upsert.Parameters.AddWithValue("$seq", seq);
                upsert.Parameters.AddWithValue("$now", now);
                upsert.ExecuteNonQuery();
            }

            return row.RoundId;
        }

        public void Sql(string sql, params object?[] values) => Scalar(sql, values);

        public object? Scalar(string sql, params object?[] values)
        {
            using SqliteConnection c = _db.Connect();
            using SqliteCommand command = c.CreateCommand();
            command.CommandText = sql;
            for (int i = 0; i < values.Length; i++)
            {
                command.Parameters.AddWithValue("$p" + i.ToString(CultureInfo.InvariantCulture), values[i] ?? DBNull.Value);
            }

            return command.ExecuteScalar();
        }

        public bool FilesHold(byte[] bytes) => new[] { Path, Path + "-wal" }.Where(File.Exists).Any(file =>
        {
            // SQLite holds the files open, which File.ReadAllBytes does not allow on Windows.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var all = new MemoryStream();
            stream.CopyTo(all);
            return all.ToArray().AsSpan().IndexOf(bytes) >= 0;
        });
    }
}
