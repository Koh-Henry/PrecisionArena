using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server.Tests;

internal sealed class RankedFileFixture : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    public RankedFileFixture()
    {
        Database = new RankedDatabase(DatabasePath);
        Database.Initialize();
    }

    internal string DatabasePath => Path.Combine(_directory.FullName, "ranked.db");
    internal RankedDatabase Database { get; }

    public void Dispose() => _directory.Delete(recursive: true);

    internal static object? Scalar(SqliteConnection db, string sql, SqliteTransaction? tx = null)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = tx;
        return command.ExecuteScalar();
    }

    internal void Execute(string sql)
    {
        using var db = Database.Open(false);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static (int Exit, string Output, string Error) RunAdmin(string path, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = AdminCommand.Run(args, path, output, error);
        return (exit, output.ToString(), error.ToString());
    }

    internal static RankedRoundRecord Read(string name) => RankedRecordSerializer.Deserialize(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", name + ".json")));

    internal static RankedRoundRecord WithIdentity(RankedRoundRecord record, long id, ulong player) => record with
    {
        Envelope = record.Envelope with
        {
            RoundId = id,
            SteamId = player,
            Shots = record.Envelope.Shots.Select(shot => shot with { ClaimedRoundId = id }).ToArray(),
        },
    };

    internal static void SeedPlayer(SqliteConnection db, ulong steamId)
    {
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO players(steam) VALUES ($steam)";
        command.Parameters.AddWithValue("$steam", steamId.ToString(CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    internal static long Insert(SqliteConnection db, RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        var packed = StoredReplay.Pack(record);
        using var tx = db.BeginTransaction();
        long seq = RoundRows.Insert(db, tx, record, finishedUtc, packed);
        tx.Commit();
        return seq;
    }
}

internal static class RankedStoreTestExtensions
{
    internal static Admission CheckIn(this RankedStore store, ulong steamId, DateTimeOffset now) =>
        store.CheckIn(steamId, now, static () => true) ?? throw new InvalidOperationException("Test admission was lost.");
}
