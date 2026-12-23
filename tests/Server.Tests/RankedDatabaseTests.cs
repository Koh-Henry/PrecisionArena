using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class RankedDatabaseTests
{
    private static object? Scalar(RankedDatabase db, string sql)
    {
        using var c = db.Connect();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    [Fact]
    public void A_new_database_has_the_schema_and_the_safe_settings()
    {
        using var folder = new TempFolder();
        var db = RankedDatabase.OpenForServer(folder.File("r.db"));

        Assert.Equal((long)RankedDatabase.SchemaVersion, Scalar(db, "PRAGMA user_version"));
        Assert.Equal((long)RankedDatabase.ApplicationId, Scalar(db, "PRAGMA application_id"));
        Assert.Equal("wal", Scalar(db, "PRAGMA journal_mode"));
        Assert.Equal(2L, Scalar(db, "PRAGMA synchronous")); // FULL
        Assert.Equal(1L, Scalar(db, "PRAGMA secure_delete"));
        Assert.Equal(1L, Scalar(db, "PRAGMA foreign_keys"));
        Assert.Equal(4L, Scalar(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('players','rounds','replays','boards')"));
    }

    [Fact]
    public void Opening_again_keeps_what_is_there()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        Scalar(RankedDatabase.OpenForServer(path), "INSERT INTO players(steam_id) VALUES(5)");
        Assert.Equal(1L, Scalar(RankedDatabase.OpenForServer(path), "SELECT COUNT(*) FROM players"));
    }

    [Theory]
    [InlineData("PRAGMA user_version=2")]
    [InlineData("PRAGMA application_id=7")]
    public void A_newer_or_foreign_database_is_refused_by_both(string change)
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        Scalar(RankedDatabase.OpenForServer(path), change);
        UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, shared);
        }

        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForAdmin(path));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(shared, File.GetUnixFileMode(path));
        }
    }

    [Theory]
    [InlineData(true, false)] // the -wal and -shm files are there, loose as well
    [InlineData(false, false)] // only the database is there; SQLite adds the others
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void A_filled_database_with_a_loose_mode_is_made_private(bool withWalFiles, bool admin)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new TempFolder();
        string path = folder.File("r.db");
        var first = RankedDatabase.OpenForServer(path);
        Scalar(first, "INSERT INTO players(steam_id) VALUES(5)");
        string[] files = [path, path + "-wal", path + "-shm"];
        UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        UnixFileMode shared = owner | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

        // An open connection keeps the -wal and -shm files; without one, the last close deletes them.
        using SqliteConnection? holder = withWalFiles ? first.Connect() : null;
        if (holder is not null)
        {
            using SqliteCommand write = holder.CreateCommand();
            write.CommandText = "INSERT INTO players(steam_id) VALUES(6)";
            write.ExecuteNonQuery();
        }

        foreach (string file in withWalFiles ? files : [path])
        {
            File.SetUnixFileMode(file, shared);
        }

        var db = admin ? RankedDatabase.OpenForAdmin(path) : RankedDatabase.OpenForServer(path);

        using SqliteConnection open = db.Connect();
        using SqliteCommand command = open.CreateCommand();
        command.CommandText = "INSERT INTO players(steam_id) VALUES(7)";
        command.ExecuteNonQuery();
        foreach (string file in files)
        {
            Assert.Equal(owner, File.GetUnixFileMode(file));
        }

        Assert.Equal(withWalFiles ? 3L : 2L, Scalar(db, "SELECT COUNT(*) FROM players"));
    }

    [Fact]
    public void Admin_makes_a_loose_read_only_database_private_and_keeps_it_read_only()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new TempFolder();
        string path = folder.File("r.db");
        Scalar(RankedDatabase.OpenForServer(path), "INSERT INTO players(steam_id) VALUES(5)");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        RankedDatabase.OpenForAdmin(path);

        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(path));
    }

    [Fact]
    public void A_file_that_is_no_database_is_refused_and_left_alone()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        byte[] text = Encoding.UTF8.GetBytes(new string('x', 5000));
        File.WriteAllBytes(path, text);
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));
        Assert.Equal(text, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_foreign_database_is_refused_and_left_alone()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using SqliteCommand command = c.CreateCommand();
            command.CommandText = "CREATE TABLE theirs(x)";
            command.ExecuteNonQuery();
        }

        byte[] before = File.ReadAllBytes(path);
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_foreign_database_written_after_the_first_look_keeps_its_mode()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new TempFolder();
        string path = folder.File("r.db");
        File.WriteAllBytes(path, []);
        UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(path, shared);
        using var other = new SqliteConnection($"Data Source={path};Pooling=False");
        other.Open();
        using SqliteCommand command = other.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE";
        command.ExecuteNonQuery();

        Task open = Task.Run(() => RankedDatabase.OpenForServer(path));
        await Task.Delay(500); // time for the first look, which sees an empty file; then it waits for the write lock
        command.CommandText = "CREATE TABLE theirs(x); COMMIT";
        command.ExecuteNonQuery();

        await Assert.ThrowsAsync<RankedDatabaseException>(() => open);
        Assert.Equal(shared, File.GetUnixFileMode(path));
    }

    [Fact]
    public void An_empty_file_is_adopted_and_made_private()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        File.WriteAllBytes(path, []); // what a crash between creation and the schema leaves
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        var db = RankedDatabase.OpenForServer(path);

        using var open = db.Connect();
        using var cmd = open.CreateCommand();
        cmd.CommandText = "INSERT INTO players(steam_id) VALUES(5)";
        cmd.ExecuteNonQuery();
        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(owner, File.GetUnixFileMode(path));
            Assert.Equal(owner, File.GetUnixFileMode(path + "-wal"));
            Assert.Equal(owner, File.GetUnixFileMode(path + "-shm"));
        }
    }

    [Fact]
    public void A_missing_folder_is_refused()
    {
        using var folder = new TempFolder();
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(folder.File("missing/r.db")));
    }

    [Fact]
    public void Admin_never_creates_a_database()
    {
        using var folder = new TempFolder();
        string path = folder.File("missing.db");
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForAdmin(path));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.db")]
    public void The_path_must_be_absolute(string path) =>
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));

    [Fact]
    public void On_Linux_only_the_owner_can_read_the_database()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new TempFolder();
        string path = folder.File("r.db");
        var db = RankedDatabase.OpenForServer(path);
        using var open = db.Connect();
        using var cmd = open.CreateCommand();
        cmd.CommandText = "INSERT INTO players(steam_id) VALUES(5)";
        cmd.ExecuteNonQuery();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path + "-wal"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path + "-shm"));
    }
}
