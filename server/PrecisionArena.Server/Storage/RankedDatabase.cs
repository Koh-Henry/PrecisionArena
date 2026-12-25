using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PrecisionArena.Server;

/// <summary>One local ranked database. Only server startup may create or migrate it.</summary>
public sealed class RankedDatabase
{
    private readonly string _path;

    public RankedDatabase(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Ranked:DatabasePath must be an absolute file path.", nameof(path));
        }

        // The lease and SQLite sidecars must be adjacent to the same file, even through an alias.
        var file = new FileInfo(path);
        _path = file.LinkTarget is null
            ? file.FullName
            : file.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                ?? throw new IOException("Could not resolve the ranked database link.");
        if (string.IsNullOrWhiteSpace(Path.GetFileName(_path)) || Directory.Exists(_path))
        {
            throw new ArgumentException("Ranked:DatabasePath must name a file.", nameof(path));
        }

        if (!Directory.Exists(Path.GetDirectoryName(_path)))
        {
            throw new DirectoryNotFoundException("The ranked database directory does not exist.");
        }
    }

    /// <summary>Hold for the server lifetime or a confirmed erasure. Leave the lock file in place on release.</summary>
    public IDisposable AcquireMaintenance() =>
        File.Open(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    internal long AvailableFreeBytes()
    {
        string folder = Path.GetDirectoryName(_path)!;
        var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder);
        return drive.AvailableFreeSpace;
    }

    public void Initialize()
    {
        if (!File.Exists(_path))
        {
            CreatePrivateFile(_path);
        }

        using var db = Connect(SqliteOpenMode.ReadWrite, initializing: true);
        InitializeSchemaAndWal(db);
    }

    /// <summary>Require a recognized ranked database before running any startup writes.</summary>
    public void InitializeExisting()
    {
        using var db = Open(readOnly: false);
        InitializeSchemaAndWal(db);
    }

    private static void InitializeSchemaAndWal(SqliteConnection db)
    {
        RankedSchema.Initialize(db);

        // Journal mode persists and cannot be changed in the migration transaction.
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = WAL";
        if (command.ExecuteScalar() is not "wal")
        {
            throw new IOException("Could not enable WAL for ranked storage.");
        }
    }

    public SqliteConnection Open(bool readOnly)
    {
        if (!File.Exists(_path))
        {
            throw new FileNotFoundException("Ranked database not found.");
        }

        return Connect(readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite);
    }

    internal static void CreatePrivateFile(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        new FileStream(path, options).Dispose();
    }

    // A restored database can have a looser mode. Never add write access or chmod a foreign file.
    internal static void RestrictAccess(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            string file = path + suffix;
            if (suffix.Length > 0 && !File.Exists(file))
            {
                continue;
            }

            var mode = File.GetUnixFileMode(file);
            if ((mode & ~owner) != 0)
            {
                File.SetUnixFileMode(file, mode & owner);
            }
        }
    }

    private SqliteConnection Connect(SqliteOpenMode mode, bool initializing = false)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 1,
            ForeignKeys = true,
        };
        var db = new SqliteConnection(options.ToString());
        try
        {
            db.Open();
            if (mode != SqliteOpenMode.ReadOnly)
            {
                using var command = db.CreateCommand();
                command.CommandText = "PRAGMA synchronous = FULL; PRAGMA secure_delete = ON";
                command.ExecuteNonQuery();
            }

            if (!initializing)
            {
                RankedSchema.Validate(db);
            }

            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
}
