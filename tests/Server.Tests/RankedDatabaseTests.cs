using System;
using System.IO;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked;
using Xunit;
using static PrecisionArena.Server.Tests.RankedFileFixture;

namespace PrecisionArena.Server.Tests;

public sealed class RankedDatabaseTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string DatabasePath => Path.Combine(_directory.FullName, "ranked.db");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void Only_startup_creates_and_lease_excludes_erasure()
    {
        string path = DatabasePath;
        var database = new RankedDatabase(path);
        var other = new RankedDatabase(Path.Combine(_directory.FullName, ".", "ranked.db"));
        Assert.Throws<FileNotFoundException>(() => database.Open(true));
        Assert.Throws<FileNotFoundException>(() => database.Open(false));
        Assert.False(File.Exists(path));

        using (database.AcquireMaintenance())
        {
            database.Initialize();
            Assert.Throws<IOException>(() => other.AcquireMaintenance());
        }

        Assert.True(File.Exists(path + ".lock"));
        using var lease = other.AcquireMaintenance();
        using var reader = other.Open(true);
        Assert.Equal(1L, Scalar(reader, "PRAGMA user_version"));
    }

    [Fact]
    public void Existing_only_never_bootstraps()
    {
        string path = DatabasePath;
        var database = new RankedDatabase(path);
        Assert.Throws<FileNotFoundException>(database.InitializeExisting);
        Assert.False(File.Exists(path));

        File.WriteAllBytes(path, []);
        Assert.Throws<InvalidDataException>(database.InitializeExisting);
        Assert.Equal(0L, new FileInfo(path).Length);

        using (var raw = OpenRaw())
        {
            Scalar(raw, "CREATE TABLE unrelated(value TEXT); PRAGMA user_version = 1");
        }

        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(database.InitializeExisting);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Existing_only_reopens_an_empty_board_and_preserves_a_saved_best()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        database.InitializeExisting();
        var store = new RankedStore(database);
        var round = RankedFileFixture.Read("completed_with_charges");
        ulong player = round.Envelope.SteamId;
        store.CheckIn(player, DateTimeOffset.UnixEpoch);
        Assert.Equal(new SaveReceipt(true, 1), store.Save(round, DateTimeOffset.UnixEpoch));
        using (var writer = database.Open(false))
        {
            Assert.Equal("delete", Scalar(writer, "PRAGMA journal_mode = DELETE"));
        }

        var reopened = new RankedDatabase(DatabasePath);
        reopened.InitializeExisting();
        using var reader = reopened.Open(true);
        Assert.Equal("wal", Scalar(reader, "PRAGMA journal_mode"));
        var board = new RankedStore(reopened).ReadBoard(player, null);
        Assert.Equal(new BoardRow(1, player, 1100, 3, DateTimeOffset.UnixEpoch), board.YourEntry);
    }

    [Fact]
    public void Admin_and_startup_refuse_another_applications_database_even_with_matching_tables()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using (var db = database.Open(false))
        {
            Scalar(db, "PRAGMA application_id = 1346458180");
        }

        Assert.Throws<InvalidDataException>(() => database.Open(true));
        Assert.Throws<InvalidDataException>(() => database.Open(false));
        Assert.Throws<InvalidDataException>(() => database.Initialize());
    }

    // xUnit 2 needs to know about skips at discovery. Probe only the privilege required on Windows.
    private sealed class FileSymlinkFactAttribute : FactAttribute
    {
        public FileSymlinkFactAttribute()
        {
            if (OperatingSystem.IsWindows())
            {
                string probe = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                try
                {
                    File.CreateSymbolicLink(probe, "target.db").Delete();
                }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 1314)
                {
                    Skip = "Creating a file symlink requires Windows Developer Mode or the symbolic link privilege.";
                }
            }
        }
    }

    [FileSymlinkFact]
    public void A_file_symlink_shares_the_database_maintenance_lease()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        string link = Path.Combine(_directory.FullName, "alias.db");
        File.CreateSymbolicLink(link, Path.GetFileName(DatabasePath));

        var viaLink = new RankedDatabase(link);
        using (database.AcquireMaintenance())
        {
            Assert.Throws<IOException>(() => { using var duplicate = viaLink.AcquireMaintenance(); });
        }

        using var lease = viaLink.AcquireMaintenance();
        Assert.Throws<IOException>(() => { using var duplicate = database.AcquireMaintenance(); });
        Assert.False(File.Exists(link + ".lock"));
    }

    [Fact]
    public void Requires_an_absolute_file_in_an_existing_directory()
    {
        Assert.Throws<ArgumentException>(() => new RankedDatabase(new RankedServerOptions().DatabasePath));
        Assert.Throws<ArgumentException>(() => new RankedDatabase("ranked.db"));
        Assert.Throws<ArgumentException>(() => new RankedDatabase(_directory.FullName));
        Assert.Throws<DirectoryNotFoundException>(() => new RankedDatabase(Path.Combine(_directory.FullName, "absent", "ranked.db")));
    }

    [Fact]
    public void Reopening_keeps_players_and_health_and_enforces_the_connection_policy()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using (var writer = database.Open(false))
        {
            Assert.Equal(1, writer.DefaultTimeout);
            Assert.Equal(1L, Scalar(writer, "PRAGMA foreign_keys"));
            Assert.Equal(1L, Scalar(writer, "PRAGMA secure_delete"));
            Assert.Equal(2L, Scalar(writer, "PRAGMA synchronous"));
            Assert.Equal("wal", Scalar(writer, "PRAGMA journal_mode"));
            Assert.Equal(0L, Scalar(writer, "SELECT probe FROM storage_health WHERE id = 1"));
            Scalar(writer, "UPDATE storage_health SET probe = 1");
            Scalar(writer, "INSERT INTO players(steam) VALUES ('18446744073709551615')");
        }

        database.Initialize();
        using var reader = database.Open(true);
        Assert.Equal(1, reader.DefaultTimeout);
        Assert.Equal(1L, Scalar(reader, "PRAGMA foreign_keys"));
        Assert.Equal(1L, Scalar(reader, "SELECT probe FROM storage_health WHERE id = 1"));
        Assert.Equal("18446744073709551615", Scalar(reader, "SELECT steam FROM players WHERE first_seen_ms IS NULL AND blocked = 0"));
        Assert.Equal(RankedBoard.CurrentId, Scalar(reader, "SELECT board FROM boards"));
        Assert.Equal(1L, Scalar(reader, "SELECT count(*) FROM boards"));
        Assert.Throws<SqliteException>(() => Scalar(reader, "DELETE FROM players"));
    }

    [Theory]
    [InlineData("CREATE TABLE unrelated(value TEXT)")]
    [InlineData("PRAGMA application_id = 1346458180")]
    [InlineData("PRAGMA user_version = 2")]
    [InlineData("PRAGMA user_version = 1")]
    public void Unknown_database_is_refused_before_switching_journal_mode(string setup)
    {
        var database = new RankedDatabase(DatabasePath);
        using var raw = OpenRaw();
        Scalar(raw, setup);
        var originalVersion = Scalar(raw, "PRAGMA user_version");
        var originalTables = Scalar(raw, "SELECT count(*) FROM sqlite_schema");
        Assert.Throws<InvalidDataException>(() => database.Open(true));
        Assert.Throws<InvalidDataException>(() => database.Open(false));
        Assert.Throws<InvalidDataException>(database.Initialize);
        Assert.Equal("delete", Scalar(raw, "PRAGMA journal_mode"));
        Assert.Equal(originalVersion, Scalar(raw, "PRAGMA user_version"));
        Assert.Equal(originalTables, Scalar(raw, "SELECT count(*) FROM sqlite_schema"));
    }

    [Theory]
    [InlineData("ALTER TABLE rounds DROP COLUMN build_id")]
    [InlineData("DROP TABLE replays; CREATE TABLE replays(round_id INTEGER PRIMARY KEY, gzip BLOB NOT NULL) STRICT")]
    [InlineData("DROP TABLE replays; CREATE TABLE replays(round_id INTEGER REFERENCES rounds(round_id) ON DELETE CASCADE, gzip BLOB NOT NULL) STRICT")]
    public void Version_one_requires_the_columns_primary_keys_and_foreign_keys(string damage)
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using (var db = database.Open(false))
        {
            Scalar(db, damage);
            Scalar(db, "PRAGMA journal_mode = DELETE");
        }

        Assert.Throws<InvalidDataException>(() => database.Open(true));
        Assert.Throws<InvalidDataException>(database.Initialize);
        using var raw = OpenRaw();
        Assert.Equal("delete", Scalar(raw, "PRAGMA journal_mode"));
    }

    [Fact]
    public void Unexpected_board_trigger_is_refused_before_it_can_erase_rounds()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using (var db = database.Open(false))
        {
            Scalar(db, "INSERT INTO players(steam) VALUES ('1')");
            Assert.Equal(1, InsertRound(db, 42));
            Scalar(db, "INSERT INTO replays(round_id, gzip) VALUES (42, x'01')");
            Scalar(db, "CREATE TRIGGER erase BEFORE INSERT ON boards BEGIN DELETE FROM rounds; END");
            Assert.Equal("delete", Scalar(db, "PRAGMA journal_mode = DELETE"));
        }

        var failure = Record.Exception(database.Initialize);
        using var raw = OpenRaw();
        Assert.Equal(1L, Scalar(raw, "SELECT count(*) FROM rounds JOIN replays USING(round_id) WHERE round_id = 42"));
        Assert.Equal("delete", Scalar(raw, "PRAGMA journal_mode"));
        Assert.IsType<InvalidDataException>(failure);
        Assert.Throws<InvalidDataException>(() => database.Open(false));
    }

    [Fact]
    public void A_full_disk_during_migration_leaves_no_partial_tables_or_version()
    {
        using (var raw = OpenRaw())
        {
            // Enough for the schema, players and its primary key, then SQLite must fail.
            Assert.Equal(3L, Scalar(raw, "PRAGMA max_page_count = 3"));
            var error = Assert.Throws<SqliteException>(() => RankedSchema.Initialize(raw));
            Assert.Equal(13, error.SqliteErrorCode); // SQLITE_FULL
        }

        using var reopened = OpenRaw();
        Assert.Equal(0L, Scalar(reopened, "PRAGMA user_version"));
        Assert.Equal(0L, Scalar(reopened, "SELECT count(*) FROM sqlite_schema"));
    }

    [Fact]
    public void Same_prefix_different_full_hash_refuses_reuse()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        string current = RankedRound.RulesHash;
        string oldHash = current[..^1] + (current[^1] == '0' ? '1' : '0');
        using (var db = database.Open(false))
        {
            Assert.Equal(current, Scalar(db, "SELECT rules_hash FROM boards"));
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE boards SET rules_hash = $hash";
            update.Parameters.AddWithValue("$hash", oldHash);
            Assert.Equal(1, update.ExecuteNonQuery());
        }

        Assert.Throws<InvalidDataException>(database.Initialize);
        using var reader = database.Open(true);
        var persistedHash = Scalar(reader, "SELECT rules_hash FROM boards");
        Assert.Equal(oldHash, persistedHash);
    }

    [Theory]
    [InlineData("UPDATE boards SET generator = generator + 1")]
    [InlineData("UPDATE boards SET timing = timing + 1")]
    public void Reusing_a_board_requires_both_version_pins(string change)
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using (var db = database.Open(false))
        {
            Scalar(db, change);
        }

        Assert.Throws<InvalidDataException>(database.Initialize);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("-1")]
    [InlineData("1.0")]
    [InlineData("18446744073709551616")]
    public void Steam_ids_require_canonical_positive_unsigned_decimal(string invalid)
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using var db = database.Open(false);
        using var insert = db.CreateCommand();
        insert.CommandText = "INSERT INTO players(steam) VALUES ($id)";
        insert.Parameters.AddWithValue("$id", invalid);
        Assert.Equal(19, Assert.Throws<SqliteException>(() => insert.ExecuteNonQuery()).SqliteErrorCode);
    }

    [Fact]
    public void Round_ids_are_signed_unique_and_distinct_from_the_permanent_sequence()
    {
        var database = new RankedDatabase(DatabasePath);
        database.Initialize();
        using var db = database.Open(false);
        Scalar(db, "INSERT INTO players(steam) VALUES ('1')");
        Assert.Equal(1, InsertRound(db, 0));
        Assert.Equal(19, Assert.Throws<SqliteException>(() => InsertRound(db, 0)).SqliteErrorCode);
        Scalar(db, "INSERT INTO replays(round_id, gzip) VALUES (0, x'01')");
        Scalar(db, "DELETE FROM rounds WHERE round_id = 0");
        Assert.Equal(0L, Scalar(db, "SELECT count(*) FROM replays"));
        Assert.Equal(1, InsertRound(db, long.MinValue));
        Assert.Equal(2L, Scalar(db, "SELECT seq FROM rounds WHERE invalidated = 0"));
    }

    private static int InsertRound(SqliteConnection db, long roundId)
    {
        using var insert = db.CreateCommand();
        insert.CommandText = """
            INSERT INTO rounds(round_id, steam, board, finished_ms, terminal, tick,
                hits, misses, expired, rejected, score, accuracy_bp, build_id,
                protection_status, protocol_version, transport, replay_hash)
            SELECT $round, '1', board, 0, 'completed', 1, 0, 0, 1, 0, 0, 0, 'test',
                'none', 3, 'wss', zeroblob(32) FROM boards
            """;
        insert.Parameters.AddWithValue("$round", roundId);
        return insert.ExecuteNonQuery();
    }

    private SqliteConnection OpenRaw()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        db.Open();
        return db;
    }
}
