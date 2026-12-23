using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// The server's own SQLite store, which a test can hold or fail, and read back. A held or failing save has written
/// nothing and holds no lock, so sign-ins carry on beside it.
/// </summary>
public sealed class TestStore : IRoundStore, IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);

    private const string RowsSql = """
        SELECT r.round_id, p.steam_id, r.board_id, r.status, r.abort_reason, r.hits, r.misses, r.expired, r.rejected, r.score,
          r.accuracy_bp, r.median_acq_ticks, r.mean_acq_x1000, r.build_id, r.protection_status, r.protocol_version, r.transport,
          r.replay_sha256, x.gzip_json
        FROM rounds r JOIN players p ON p.id = r.player_id LEFT JOIN replays x ON x.seq = r.seq
        ORDER BY r.seq
        """;

    private readonly RankedDatabase _database;
    private readonly SqliteRoundStore _store;

    public TestStore(string databasePath)
    {
        _database = RankedDatabase.OpenForServer(databasePath);
        _store = new SqliteRoundStore(_database);
    }

    /// <summary>Set unless a test resets it, which holds the writer inside <see cref="Save"/>.</summary>
    public ManualResetEventSlim SavesMayRun { get; } = new(initialState: true);

    /// <summary>Released once as each save starts, held or not: it says that a round has ended and is waiting to be stored.</summary>
    public SemaphoreSlim SaveStarted { get; } = new(0);

    /// <summary>Set unless a test resets it, which holds every board read.</summary>
    public ManualResetEventSlim ReadsMayRun { get; } = new(initialState: true);

    /// <summary>Released once as each board read starts, held or not.</summary>
    public SemaphoreSlim ReadStarted { get; } = new(0);

    public volatile bool FailSaves;

    public volatile bool FailReads;

    /// <summary>The host's writer, which <see cref="Snapshot"/> waits for.</summary>
    internal RoundWriter? Writer { get; set; }

    public PlayerSignIn SignIn(ulong steamId) => Read(() => _store.SignIn(steamId));

    public SavedRound Save(long playerId, RankedRoundRecord record)
    {
        SaveStarted.Release();
        SavesMayRun.Wait();
        return FailSaves ? throw new IOException("the test fails saves") : _store.Save(playerId, record);
    }

    public BoardPage Top(string boardId, long playerId, int offset, int count) => ReadBoard(() => _store.Top(boardId, playerId, offset, count));

    public BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds) => ReadBoard(() => _store.Friends(boardId, playerId, steamIds));

    public IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds) => _store.BlockedById(playerIds);

    public void Block(ulong steamId) => Execute(
        "INSERT INTO players(steam_id, blocked) VALUES($steam, 1) ON CONFLICT(steam_id) DO UPDATE SET blocked = 1", steamId);

    public void Unblock(ulong steamId) => Execute("UPDATE players SET blocked = 0 WHERE steam_id = $steam", steamId);

    public void Forget(ulong steamId) => Execute(
        """
        BEGIN IMMEDIATE;
        DELETE FROM boards WHERE player_id IN (SELECT id FROM players WHERE steam_id = $steam);
        DELETE FROM rounds WHERE player_id IN (SELECT id FROM players WHERE steam_id = $steam);
        DELETE FROM players WHERE steam_id = $steam;
        COMMIT;
        """,
        steamId);

    /// <summary>Every stored round in the order stored, once the writer has nothing left from before this call.</summary>
    public IReadOnlyList<RankedRoundRecord> Snapshot() => StoredRows()
        .Select(r => RankedRecordSerializer.Deserialize(Encoding.UTF8.GetString(StoredReplay.Unpack(r.Gzip!))))
        .ToArray();

    /// <summary>Every row of the table, joined to nothing, so that one whose player is gone still counts. It doesn't wait for the writer.</summary>
    public long CountRows(string table)
    {
        using SqliteConnection c = _database.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM " + table;
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>As <see cref="Snapshot"/>, as the database holds them.</summary>
    internal IReadOnlyList<(StoredRoundRow Row, byte[] Sha256, byte[]? Gzip)> StoredRows()
    {
        // Never read past a held save: it would look like an empty store.
        if (Writer?.WhenIdleAsync() is { } idle && !idle.Wait(IdleTimeout))
        {
            throw new TimeoutException($"the round writer was not idle within {IdleTimeout}");
        }

        using SqliteConnection c = _database.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = RowsSql;
        using SqliteDataReader r = command.ExecuteReader();
        var rows = new List<(StoredRoundRow, byte[], byte[]?)>();
        while (r.Read())
        {
            var result = new Simulation.ReplayResult(
                r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetInt32(9), r.GetInt32(10),
                r.IsDBNull(11) ? null : r.GetInt32(11), r.IsDBNull(12) ? null : r.GetInt64(12));
            var row = new StoredRoundRow(
                r.GetInt64(0), unchecked((ulong)r.GetInt64(1)), r.GetString(2), r.GetInt32(3) == 0, r.IsDBNull(4) ? null : r.GetString(4),
                result, new ClientClaims(r.GetString(13), r.GetString(14), r.GetInt32(15)), r.GetString(16));
            rows.Add((row, (byte[])r.GetValue(17), r.IsDBNull(18) ? null : (byte[])r.GetValue(18)));
        }

        return rows;
    }

    public void Dispose()
    {
        _store.Dispose();
        SavesMayRun.Dispose();
        SaveStarted.Dispose();
        ReadsMayRun.Dispose();
        ReadStarted.Dispose();
    }

    private BoardPage ReadBoard(Func<BoardPage> read)
    {
        ReadStarted.Release();
        ReadsMayRun.Wait();
        return Read(read);
    }

    private T Read<T>(Func<T> read) => FailReads ? throw new IOException("the test fails reads") : read();

    private void Execute(string sql, ulong steamId)
    {
        using SqliteConnection c = _database.Connect();
        using SqliteCommand command = c.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$steam", unchecked((long)steamId));
        command.ExecuteNonQuery();
    }
}
