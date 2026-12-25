using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class BoardQueriesTests
{
    private const ulong Aster = 2;
    private const ulong Rook = 1;
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(123456789);
    private static readonly RankedRoundRecord Completed = RankedFileFixture.Read("completed_with_charges");

    [Fact]
    public void Ranking_seeks_one_winning_round_per_player_using_the_existing_index()
    {
        using var file = new RankedFileFixture();
        using var db = file.Database.Open(true);
        using var command = db.CreateCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {BoardQueries.Ranking} SELECT * FROM ranked";
        command.Parameters.AddWithValue("$board", RankedBoard.CurrentId);
        using var rows = command.ExecuteReader();
        var plan = new List<string>();
        while (rows.Read())
        {
            plan.Add(rows.GetString(3));
        }

        Assert.Contains(plan, step => step.Contains("rounds_by_board") && step.Contains("steam=?"));
    }

    [Fact]
    public void Best_changes_only_when_order_improves()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        Assert.Equal(new Admission(false, null), store.CheckIn(Aster, Now));
        store.CheckIn(Rook, Now);

        Assert.Equal(new SaveReceipt(true, 1), store.Save(Round(1, Aster, 6800, 8), Now));
        Assert.Equal(new SaveReceipt(true, 2), store.Save(Round(2, Rook, 6800, 10), Now));
        var rook6800With8 = store.Save(Round(3, Rook, 6800, 8), Now);
        var rook6900 = store.Save(Round(4, Rook, 6900, 12), Now);
        var laterLower = store.Save(Round(5, Rook, 6700, 1), Now);
        Assert.Equal(new SaveReceipt(true, 2), rook6800With8);
        Assert.Equal(new SaveReceipt(true, 1), rook6900);
        Assert.Equal(new SaveReceipt(false, 1), laterLower);
        Assert.Equal(new BestEntryDto { Score = 6900, Misses = 12, Rank = 1 }, store.CheckIn(Rook, Now).Best);

        Execute(file, "UPDATE rounds SET invalidated = 1 WHERE round_id = 4");
        var friends = store.ReadBoard(Aster, [Rook, Rook, 999]);
        Assert.Equal(RankedBoard.CurrentId, friends.BoardId);
        Assert.Equal(2, Assert.Single(friends.Entries).Rank);
        Assert.Equal(new BoardRow(2, Rook, 6800, 8, Now), friends.Entries[0]);
        Assert.Equal(new BoardRow(1, Aster, 6800, 8, Now), friends.YourEntry);
        Assert.Equal(new BestEntryDto { Score = 6800, Misses = 8, Rank = 2 }, store.CheckIn(Rook, Now).Best);
    }

    [Fact]
    public void Restart_and_backward_clock_preserve_sequence()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(Aster, Now);
        store.CheckIn(Rook, Now);
        var firstUtc = Now.AddMinutes(1);
        store.Save(Round(9, Aster, 300, 1), firstUtc.AddHours(1));
        store.Save(Round(8, Rook, 300, 1), firstUtc.ToOffset(TimeSpan.FromHours(2)).AddTicks(9999));

        var reopened = new RankedDatabase(file.DatabasePath);
        reopened.Initialize();
        var restarted = new RankedStore(reopened);
        var tied = restarted.Save(Round(7, Rook, 300, 1), Now);
        Assert.Equal(new SaveReceipt(false, 2), tied);
        var top = restarted.ReadBoard(Rook, null);
        var own = Assert.IsType<BoardRow>(top.YourEntry);
        Assert.Equal(firstUtc, own.AchievedUtc);
        Assert.Equal(TimeSpan.Zero, own.AchievedUtc.Offset);
        Assert.Equal(own, top.Entries[1]);
        Assert.Equal(new BestEntryDto { Score = 300, Misses = 1, Rank = 2 }, restarted.CheckIn(Rook, Now).Best);
    }

    [Fact]
    public void Top_caps_at_100_and_friends_preserve_global_order_even_outside_top()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        for (int id = 1; id <= 101; id++)
        {
            store.CheckIn((ulong)id, Now);
            store.Save(Round(id, (ulong)id, id, 0), Now);
        }

        var top = store.ReadBoard(1, null);
        Assert.Equal(100, top.Entries.Length);
        Assert.Equal(Enumerable.Range(1, 100), top.Entries.Select(row => row.Rank));
        Assert.Equal(new BoardRow(101, 1, 1, 0, Now), top.YourEntry);
        Assert.Equal(new BestEntryDto { Score = 1, Misses = 0, Rank = 101 }, store.CheckIn(1, Now).Best);
        var friends = store.ReadBoard(1, [1, 50, 1, 101]);
        Assert.Equal([1, 52, 101], friends.Entries.Select(row => row.Rank));
        Assert.Equal(top.YourEntry, friends.Entries[2]);
        var empty = store.ReadBoard(1, []);
        Assert.Empty(empty.Entries);
        Assert.Equal(top.YourEntry, empty.YourEntry);
    }

    [Fact]
    public void First_zero_counts_and_aborts_never_earn_a_rank()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        var abort = RankedFileFixture.Read("aborted_in_countdown");
        ulong player = abort.Envelope.SteamId;
        Assert.Throws<InvalidDataException>(() => store.Save(abort, Now));
        Assert.Null(store.ReadBoard(player, null).YourEntry);
        store.CheckIn(player, Now);
        Assert.Equal(new SaveReceipt(false, null), store.Save(abort, Now));
        Assert.Null(store.CheckIn(player, Now).Best);
        Assert.Empty(store.ReadBoard(player, null).Entries);
        Assert.Equal(new SaveReceipt(true, 1), store.Save(Round(1, player, 0, 0), Now));
        var anotherAbort = abort with { Envelope = abort.Envelope with { RoundId = 2 } };
        Assert.Equal(new SaveReceipt(false, null), store.Save(anotherAbort, Now));

        using var db = file.Database.Open(true);
        Assert.Empty(StoredAudit.Check(db, abort.Envelope.RoundId));
        Assert.Equal(3L, Scalar(db, "SELECT count(*) FROM rounds JOIN replays USING(round_id)"));
    }

    [Fact]
    public void Lost_admission_rolls_back_even_the_first_seen_update_of_an_existing_player()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        Execute(file, "INSERT INTO players(steam) VALUES ('1')");
        Assert.Null(store.CheckIn(Rook, Now, static () => false));
        using var db = file.Database.Open(true);
        Assert.Equal(1L, Scalar(db, "SELECT count(*) FROM players WHERE first_seen_ms IS NULL"));
        store.CheckIn(Rook, Now.AddMilliseconds(1));
        Assert.Equal(123456790L, Scalar(db, "SELECT first_seen_ms FROM players"));
    }

    [Fact]
    public void A_preemptive_block_preserves_first_successful_sign_in_and_hides_saves_until_unblocked()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        Execute(file, "INSERT INTO players(steam, blocked, block_reason) VALUES ('1', 1, 'private')");
        Assert.Equal(new Admission(true, null), store.CheckIn(Rook, Now));
        using var db = file.Database.Open(true);
        Assert.Equal(DBNull.Value, Scalar(db, "SELECT first_seen_ms FROM players WHERE block_reason = 'private'"));

        Execute(file, "UPDATE players SET blocked = 0 WHERE steam = '1'");
        Assert.Equal(new Admission(false, null), store.CheckIn(Rook, Now.AddMilliseconds(1)));
        store.CheckIn(Rook, Now);
        Assert.Equal(123456790L, Scalar(db, "SELECT first_seen_ms FROM players"));
        store.Save(Round(1, Rook, 100, 1), Now);
        Execute(file, "UPDATE players SET blocked = 1 WHERE steam = '1'");
        Assert.Equal(new SaveReceipt(false, null), store.Save(Round(2, Rook, 200, 2), Now));
        Assert.Equal(new Admission(true, null), store.CheckIn(Rook, Now));
        Assert.Empty(store.ReadBoard(Aster, [Rook]).Entries);
        Assert.Null(store.ReadBoard(Rook, null).YourEntry);
        Assert.Equal(2L, Scalar(db, "SELECT count(*) FROM rounds JOIN replays USING(round_id)"));

        Execute(file, "UPDATE players SET blocked = 0 WHERE steam = '1'");
        Assert.Equal(new BestEntryDto { Score = 200, Misses = 2, Rank = 1 }, store.CheckIn(Rook, Now).Best);
        Assert.Equal(123456790L, Scalar(db, "SELECT first_seen_ms FROM players"));
    }

    [Fact]
    public void A_rotated_board_starts_fresh_without_removing_older_results()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(Rook, Now);
        store.Save(Round(1, Rook, 999, 0), Now);
        Execute(file, """
            INSERT INTO boards SELECT 'old', rules_hash, generator + 1, timing FROM boards;
            UPDATE rounds SET board = 'old'
            """);

        Assert.Empty(store.ReadBoard(Rook, null).Entries);
        Assert.Null(store.CheckIn(Rook, Now).Best);
        Assert.Equal(new SaveReceipt(true, 1), store.Save(Round(2, Rook, 10, 9), Now));
        using var db = file.Database.Open(true);
        Assert.Equal(2L, Scalar(db, "SELECT count(*) FROM rounds JOIN replays USING(round_id)"));
    }

    [Fact]
    public void Visibility_change_during_read_applies_only_to_the_next_snapshot()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(Aster, Now);
        store.CheckIn(Rook, Now);
        store.Save(Round(1, Rook, 100, 2), Now);
        store.Save(Round(2, Aster, 100, 1), Now);

        // Pause the real query at its first visibility check. Commit a block on another WAL connection.
        using var reader = file.Database.Open(true);
        bool changed = false;
        reader.CreateFunction<long, long>("block_once", blocked =>
        {
            if (!changed)
            {
                Execute(file, "UPDATE players SET blocked = 1 WHERE steam = '2'");
                changed = true;
            }

            return blocked;
        });
        Scalar(reader, "CREATE TEMP VIEW players AS SELECT steam, block_once(blocked) AS blocked FROM main.players");
        var snapshot = BoardQueries.Read(reader, Rook, [Aster]);
        Assert.True(changed);
        Assert.Equal(new BoardRow(1, Aster, 100, 1, Now), Assert.Single(snapshot.Entries));
        Assert.Equal(new BoardRow(2, Rook, 100, 2, Now), snapshot.YourEntry);

        var refreshed = store.ReadBoard(Rook, [Aster]);
        Assert.Empty(refreshed.Entries);
        Assert.Equal(new BoardRow(1, Rook, 100, 2, Now), refreshed.YourEntry);
    }

    [Fact]
    public void Replay_insert_failure_rolls_back_round_and_preserves_previous_best()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(Rook, Now);
        store.Save(Round(1, Rook, 100, 0), Now);
        Execute(file, "CREATE UNIQUE INDEX one_replay ON replays((1))");
        var better = Round(2, Rook, 200, 0);
        Assert.Throws<SqliteException>(() => store.Save(better, Now));
        Assert.Equal(new BoardRow(1, Rook, 100, 0, Now), store.ReadBoard(Rook, null).YourEntry);
        Execute(file, "DROP INDEX one_replay");
        Assert.Equal(new SaveReceipt(true, 1), store.Save(better, Now));
    }

    [Fact]
    public void Probe_commits_only_a_health_toggle_and_preserves_unsigned_id()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database);
        store.CheckIn(ulong.MaxValue, Now);
        store.Save(Round(1, ulong.MaxValue, 300, 4), Now);
        using var db = file.Database.Open(true);
        store.Probe();
        Assert.Equal(1L, Scalar(db, "SELECT probe FROM storage_health"));
        store.Probe();
        Assert.Equal(0L, Scalar(db, "SELECT probe FROM storage_health"));
        Assert.Equal(1L, Scalar(db, "SELECT count(*) FROM players"));
        Assert.Equal(1L, Scalar(db, "SELECT count(*) FROM rounds JOIN replays USING(round_id)"));
        var board = store.ReadBoard(ulong.MaxValue, [ulong.MaxValue]);
        Assert.Equal(new BoardRow(1, ulong.MaxValue, 300, 4, Now), Assert.Single(board.Entries));
        Assert.Equal(board.YourEntry, board.Entries[0]);
    }

    // Synthetic outcomes exercise the ordering independently of Chaos scoring.
    private static RankedRoundRecord Round(long id, ulong steam, int score, int misses) => Completed with
    {
        Envelope = Completed.Envelope with { RoundId = id, SteamId = steam },
        Replay = Completed.Replay with { Result = Completed.Replay.Result with { Score = score, Misses = misses } },
    };

    private static void Execute(RankedFileFixture file, string sql)
    {
        using var db = file.Database.Open(false);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
