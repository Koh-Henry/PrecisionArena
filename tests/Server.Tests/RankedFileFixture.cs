using System;
using System.Globalization;
using System.IO;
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

    internal static RankedRoundRecord Read(string name) => RankedRecordSerializer.Deserialize(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", name + ".json")));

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
