using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class SqliteRoundStoreTests : IDisposable
{
    private static readonly string Board = RankedBoard.CurrentId;
    private readonly TempFolder _folder = new();
    private readonly RankedDatabase _db;
    private readonly SqliteRoundStore _store;

    public SqliteRoundStoreTests()
    {
        _db = RankedDatabase.OpenForServer(_folder.File("r.db"));
        _store = new SqliteRoundStore(_db);
    }

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private SavedRound Play(ulong steamId, int score, int misses) =>
        _store.Save(_store.SignIn(steamId).PlayerId, StoreRecords.Completed(steamId, score, misses));

    [Fact]
    public void NewBest_and_rank_follow_the_board_order()
    {
        Assert.Equal(new SavedRound(true, 1), Play(1, 500, 3));
        Assert.Equal(new SavedRound(true, 1), Play(2, 500, 2));  // fewer misses wins
        Assert.Equal(new SavedRound(true, 3), Play(3, 500, 3));  // a full tie goes to the round stored first
        Assert.Equal(new SavedRound(false, 2), Play(1, 400, 0)); // not a best: the rank is still their entry's
        Assert.Equal(new SavedRound(false, 2), Play(1, 500, 3)); // equal is not better
        Assert.Equal(new SavedRound(true, 1), Play(3, 600, 9));
    }

    [Fact]
    public void An_aborted_round_is_stored_and_never_ranks()
    {
        long id = _store.SignIn(1).PlayerId;
        Assert.Equal(new SavedRound(false, null), _store.Save(id, StoreRecords.Aborted(1)));
        Assert.Empty(_store.Top(Board, id, 0, 25).Entries);
        Assert.Equal(1L, Count("rounds"));
        Assert.Equal(1L, Count("replays"));
    }

    [Fact]
    public void Sign_in_keeps_one_player_and_returns_their_best()
    {
        PlayerSignIn first = _store.SignIn(ulong.MaxValue);
        Assert.Equal((false, null), (first.Blocked, first.Best));
        Play(ulong.MaxValue, 700, 1);
        PlayerSignIn again = _store.SignIn(ulong.MaxValue);
        Assert.Equal(first.PlayerId, again.PlayerId);
        Assert.Equal(new BestEntryDto { Score = 700, Misses = 1, Rank = 1 }, again.Best);
        Assert.Equal(ulong.MaxValue, _store.Top(Board, again.PlayerId, 0, 25).YourEntry!.SteamId);
        Assert.Equal(ulong.MaxValue, Assert.Single(_store.Friends(Board, again.PlayerId, [ulong.MaxValue]).Entries).SteamId);
    }

    [Fact]
    public void Board_reads_match_an_oracle_with_many_ties_blocks_and_pages()
    {
        var random = new Random(1);
        var rounds = new List<(ulong Player, int Score, int Misses, int Order)>();
        for (int i = 0; i < 400; i++)
        {
            ulong player = (ulong)random.Next(1, 61);
            int score = random.Next(0, 5) * 100, misses = random.Next(0, 3);
            Play(player, score, misses);
            rounds.Add((player, score, misses, i));
        }

        ulong[] blocked = [3, 17, 42];
        foreach (ulong id in blocked)
        {
            Block(id);
        }

        var expected = rounds.Where(r => !blocked.Contains(r.Player))
            .GroupBy(r => r.Player)
            .Select(g => g.OrderByDescending(r => r.Score).ThenBy(r => r.Misses).ThenBy(r => r.Order).First())
            .OrderByDescending(r => r.Score).ThenBy(r => r.Misses).ThenBy(r => r.Order)
            .Select((r, i) => (Rank: i + 1, r.Player, r.Score, r.Misses)).ToList();

        long viewer = _store.SignIn(expected[30].Player).PlayerId;
        var pages = new[] { 0, 25, 50 }.SelectMany(o => _store.Top(Board, viewer, o, 25).Entries).Select(Key).ToList();
        Assert.Equal(expected, pages);
        foreach (var entry in expected)
        {
            Assert.Equal(entry, Key(_store.Top(Board, _store.SignIn(entry.Player).PlayerId, 0, 25).YourEntry!));
        }

        foreach (ulong id in blocked)
        {
            Assert.Null(_store.Top(Board, _store.SignIn(id).PlayerId, 0, 25).YourEntry);
        }

        ulong[] friends = [expected[40].Player, expected[2].Player, 3, 9999];
        BoardPage page = _store.Friends(Board, viewer, friends);
        Assert.Equal([expected[2], expected[40]], page.Entries.Select(Key));
        Assert.Equal(expected[30], Key(page.YourEntry!));

        static (int, ulong, int, int) Key(LeaderboardEntryDto e) => (e.Rank, e.SteamId, e.Score, e.Misses);
    }

    [Fact]
    public void A_blocked_player_gets_no_rank_but_keeps_their_entry_for_later()
    {
        Play(1, 100, 0);
        Block(1);
        Assert.Equal(new SavedRound(false, null), _store.Save(_store.SignIn(1).PlayerId, StoreRecords.Completed(1, 900, 0)));
        PlayerSignIn blocked = _store.SignIn(1);
        Assert.True(blocked.Blocked);
        Assert.Null(blocked.Best);
        Assert.Null(_store.Top(Board, blocked.PlayerId, 0, 25).YourEntry);
        Assert.Null(_store.Friends(Board, blocked.PlayerId, [1]).YourEntry);
        Assert.True(_store.BlockedById([blocked.PlayerId])[blocked.PlayerId]);
        Run("UPDATE players SET blocked = 0");
        Assert.Equal(900, _store.SignIn(1).Best!.Score);
    }

    [Fact]
    public void A_save_for_a_forgotten_player_fails_and_adds_nothing()
    {
        long id = _store.SignIn(1).PlayerId;
        Run("DELETE FROM players");
        Assert.Throws<SqliteException>(() => _store.Save(id, StoreRecords.Completed(1, 100, 0)));
        Assert.Equal((0L, 0L, 0L, 0L), (Count("players"), Count("rounds"), Count("replays"), Count("boards")));
        Assert.NotEqual(id, _store.SignIn(1).PlayerId);
        Assert.False(_store.BlockedById([id]).ContainsKey(id));
    }

    [Fact]
    public void A_failed_save_leaves_nothing_and_the_store_still_works()
    {
        long id = _store.SignIn(1).PlayerId;
        var record = StoreRecords.Completed(1, 100, 0);
        _store.Save(id, record);
        Assert.Throws<SqliteException>(() => _store.Save(id, record)); // the same round id
        Assert.Equal((1L, 1L), (Count("rounds"), Count("replays")));
        Assert.True(Play(1, 200, 0).NewBest);
    }

    [Fact]
    public void A_save_that_fails_at_the_board_leaves_no_round_behind()
    {
        long id = _store.SignIn(1).PlayerId;
        Run("CREATE TRIGGER fail BEFORE INSERT ON boards BEGIN SELECT RAISE(ABORT, 'x'); END");
        Assert.Throws<SqliteException>(() => _store.Save(id, StoreRecords.Completed(1, 100, 0)));
        Assert.Equal((0L, 0L, 0L), (Count("rounds"), Count("replays"), Count("boards")));
        Run("DROP TRIGGER fail");
        Assert.True(_store.Save(id, StoreRecords.Completed(1, 100, 0)).NewBest);
    }

    [Fact]
    public async Task A_save_waits_for_another_writer_and_then_succeeds()
    {
        long id = _store.SignIn(1).PlayerId;
        using SqliteConnection other = _db.Connect();
        Task<SavedRound> save;
        using (SqliteTransaction held = other.BeginTransaction(deferred: false))
        {
            save = Task.Run(() => _store.Save(id, StoreRecords.Completed(1, 100, 0)));
            await Task.Delay(500);
            Assert.False(save.IsCompleted);
            held.Commit();
        }

        Assert.Equal(new SavedRound(true, 1), await save.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void A_save_that_gives_up_on_a_held_lock_leaves_nothing_and_the_next_one_works()
    {
        long id = _store.SignIn(1).PlayerId;
        var record = StoreRecords.Completed(1, 100, 0);
        using (SqliteConnection other = _db.Connect())
        using (SqliteTransaction held = other.BeginTransaction(deferred: false))
        {
            var refused = Assert.Throws<SqliteException>(() => _store.Save(id, record)); // waits out the server's 5 s
            Assert.Equal(5, refused.SqliteErrorCode); // SQLITE_BUSY
        }

        Assert.Equal((0L, 0L, 0L), (Count("rounds"), Count("replays"), Count("boards")));
        Assert.True(_store.Save(id, record).NewBest);
    }

    [Fact]
    public void Rounds_survive_reopening_and_verify_byte_for_byte()
    {
        var record = StoreRecords.Completed(1, 100, 0);
        _store.Save(_store.SignIn(1).PlayerId, record);
        _store.Dispose();
        using var reopened = new SqliteRoundStore(RankedDatabase.OpenForServer(_db.Path));
        Assert.Equal(100, reopened.SignIn(1).Best!.Score);
        byte[] stored = StoredReplay.Unpack((byte[])Scalar("SELECT gzip_json FROM replays"));
        Assert.Equal(RankedRecordSerializer.Serialize(record), Encoding.UTF8.GetString(stored));
        Assert.Equal(SHA256.HashData(stored), (byte[])Scalar("SELECT replay_sha256 FROM rounds"));
    }

    [Theory]
    [InlineData(nameof(BoardSql.Top)), InlineData(nameof(BoardSql.Rank))]
    public void The_board_queries_walk_the_board_index_without_sorting(string name)
    {
        string plan = Explain(name == nameof(BoardSql.Top) ? BoardSql.Top : BoardSql.Rank);
        Assert.Contains("boards_order", plan);
        Assert.DoesNotContain("TEMP B-TREE", plan);
    }

    private long Count(string table) => (long)Scalar("SELECT COUNT(*) FROM " + table);

    private object Scalar(string sql)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()!;
    }

    private void Run(string sql)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private void Block(ulong steamId)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = "UPDATE players SET blocked = 1 WHERE steam_id = $steam";
        command.Parameters.AddWithValue("$steam", unchecked((long)steamId));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private string Explain(string sql)
    {
        using SqliteConnection c = _db.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (string parameter in Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct())
        {
            command.Parameters.AddWithValue(parameter, 1);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var details = new List<string>();
        while (reader.Read())
        {
            details.Add(reader.GetString(reader.GetOrdinal("detail")));
        }

        return string.Join('\n', details);
    }
}
