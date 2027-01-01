using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Ranked;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class AdminInspectionTests
{
    private static readonly RankedRoundRecord Completed = RankedFileFixture.Read("completed_with_charges");
    private static readonly RankedRoundRecord Aborted = RankedFileFixture.Read("aborted_in_countdown");

    [Fact]
    public async Task Inspection_needs_neither_Steam_nor_certificate()
    {
        using var file = new RankedFileFixture();
        Save(file, Completed, 42);
        Save(file, Aborted, 0);

        var (exit, stdout, stderr) = await Server(file.DatabasePath, "admin", "stats");
        Assert.Equal(0, exit);
        Assert.Contains("replays=2", stdout);
        Assert.DoesNotContain("Steam", stderr);
        Assert.Empty(stderr);

        var verified = await Server(file.DatabasePath, "admin", "verify", "all");
        Assert.Equal(0, verified.Exit);
        Assert.Contains("checked=2 failed=0", verified.Output);
        Assert.Empty(verified.Error);
    }

    [Fact]
    public async Task Bad_paths_and_invalid_commands_do_not_start_the_server_or_create_a_database()
    {
        using var file = new RankedFileFixture();
        string typo = file.DatabasePath + ".typo";
        foreach (string path in new[] { "", typo })
        {
            var (exit, stdout, stderr) = await Server(path, "admin", "stats");
            Assert.Equal(1, exit);
            Assert.Empty(stdout);
            Assert.Contains("DatabasePath", stderr);
            Assert.DoesNotContain(typo, stderr);
        }

        var invalid = await Server(typo, "admin", "stats", "unexpected");
        Assert.Equal(2, invalid.Exit);
        Assert.Contains("Usage", invalid.Error);
        Assert.DoesNotContain("unexpected", invalid.Error);
        Assert.Equal(2, (await Server(typo, "admn", "stats")).Exit);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(typo)!, "*.typo*"));
    }

    [Fact]
    public void Malformed_commands_show_usage_before_opening_the_database()
    {
        string[][] malformed =
        [
            [], ["Stats"], ["stats", "extra"], ["verify"], ["verify", "all", "extra"],
            ["verify", "ALL"], ["verify", "0", "extra"], ["verify", ""], ["verify", "+0"],
            ["verify", "-1"], ["verify", " 0"], ["verify", "1.0"], ["verify", "9223372036854775808"],
            ["verify", "0\0"], ["unknown", Completed.Envelope.RoundKey],
            ["review"], ["review", "ALL"], ["review", "-1"], ["review", "0\0"], ["review", "all", "extra"],
        ];
        foreach (string[] command in malformed)
        {
            var (exit, stdout, stderr) = Run("", command);
            Assert.Equal(2, exit);
            Assert.Empty(stdout);
            Assert.Contains("Usage", stderr);
            Assert.DoesNotContain(Completed.Envelope.RoundKey, stderr);
        }
    }

    [Fact]
    public void Inspection_refuses_an_unknown_schema_without_changing_it()
    {
        using var file = new RankedFileFixture();
        Execute(file, "PRAGMA user_version = 2");
        byte[] before = File.ReadAllBytes(file.DatabasePath);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "verify", "all");
        Assert.Equal(1, exit);
        Assert.Empty(stdout);
        Assert.NotEmpty(stderr);
        Assert.DoesNotContain(file.DatabasePath, stderr);
        Assert.DoesNotContain("Exception", stderr);
        Assert.Equal(before, File.ReadAllBytes(file.DatabasePath));
    }

    [Fact]
    public void Stats_counts_all_history_but_only_current_eligible_players_once()
    {
        using var file = new RankedFileFixture();
        Save(file, Completed, 1);
        Save(file, Completed, 2);
        Save(file, Completed, 3, 2);
        Save(file, Completed, 4, 3);
        Save(file, Completed, 5, 4);
        Save(file, Aborted, 6, 5);
        Execute(file, """
            UPDATE players SET blocked = 1, block_reason = 'private' WHERE steam = '2';
            INSERT INTO players(steam, blocked) VALUES ('6', 1), ('7', 0);
            UPDATE rounds SET invalidated = 1, invalid_reason = 'private' WHERE round_id = 4;
            INSERT INTO boards SELECT 'old', rules_hash, generator + 1, timing FROM boards;
            UPDATE rounds SET board = 'old' WHERE round_id = 5;
            DELETE FROM replays WHERE round_id = 6;
            """);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "stats");
        Assert.Equal(0, exit);
        Assert.Empty(stderr);
        Assert.Equal("players=7 blocked=2 completed=5 aborted=1 invalidated=1 replays=5 eligible=1", stdout.Trim());
    }

    [Fact]
    public void Verify_accepts_zero_and_distinguishes_missing_ids_from_bad_syntax()
    {
        using var file = new RankedFileFixture();
        Save(file, Aborted, 0);
        Save(file, Completed, 42);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "verify", "0");
        Assert.Equal(0, exit);
        Assert.Contains("checked=1 failed=0", stdout);
        Assert.Empty(stderr);

        var missing = Run(file.DatabasePath, "verify", "9223372036854775807");
        Assert.Equal(1, missing.Exit);
        Assert.Contains("checked=1 failed=1", missing.Output);
        Assert.Contains("missing", missing.Error);
    }

    [Fact]
    public void Verify_all_counts_past_corruption()
    {
        using var file = new RankedFileFixture();
        Save(file, Aborted, 0);
        Save(file, Completed, 42);
        Save(file, Aborted, 43);
        string secret = Completed.Envelope.RoundKey;
        Execute(file, "UPDATE replays SET gzip = x'ff' WHERE round_id = 42");
        byte[] before = File.ReadAllBytes(file.DatabasePath);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "verify", "all");
        Assert.Equal(1, exit);
        Assert.Contains("checked=3 failed=1", stdout);
        Assert.Contains("round=42", stderr);
        Assert.Contains("replay", stderr);
        Assert.DoesNotContain(secret, stdout + stderr);
        Assert.Equal(before, File.ReadAllBytes(file.DatabasePath));
    }

    [Fact]
    public void Verify_all_reports_missing_pairs_and_audits_hidden_and_older_results()
    {
        using var file = new RankedFileFixture();
        Save(file, Aborted, 0);
        Save(file, Completed, 42);
        Save(file, Aborted, 43);
        Execute(file, """
            DELETE FROM replays WHERE round_id = 0;
            PRAGMA foreign_keys = OFF;
            INSERT INTO replays(round_id, gzip) VALUES (99, x'ff');
            UPDATE players SET blocked = 1;
            UPDATE rounds SET invalidated = 1, build_id = 'sensitive' WHERE round_id = 42;
            INSERT INTO boards SELECT 'old', rules_hash, generator + 1, timing FROM boards;
            UPDATE rounds SET board = 'old' WHERE round_id = 43;
            """);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "verify", "all");
        Assert.Equal(1, exit);
        Assert.Contains("checked=4 failed=4", stdout);
        Assert.Contains("round=0 mismatches=missing", stderr);
        Assert.Contains("round=99 mismatches=missing", stderr);
        Assert.Contains("round=42 mismatches=build", stderr);
        Assert.Contains("round=43 mismatches=board", stderr);
        Assert.DoesNotContain("sensitive", stdout + stderr);
        Assert.DoesNotContain(Completed.Envelope.RoundKey, stdout + stderr);
    }

    internal static (int Exit, string Output, string Error) Run(string path, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = AdminCommand.Run(args, path, output, error);
        return (exit, output.ToString(), error.ToString());
    }

    internal static void Execute(RankedFileFixture file, string sql)
    {
        using var db = file.Database.Open(false);
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static void Save(RankedFileFixture file, RankedRoundRecord record, long id, ulong player = 1)
    {
        var store = new RankedStore(file.Database);
        store.CheckIn(player, DateTimeOffset.UnixEpoch);
        var envelope = record.Envelope with
        {
            RoundId = id,
            SteamId = player,
            Shots = record.Envelope.Shots.Select(shot => shot with { ClaimedRoundId = id }).ToArray(),
        };
        store.Save(record with { Envelope = envelope }, DateTimeOffset.UnixEpoch);
    }

    internal static Task<(int Exit, string Output, string Error)> Server(string path, params string[] args) =>
        ServerWith(path, [], args);

    internal static async Task<(int Exit, string Output, string Error)> ServerWith(
        string path, (string Name, string Value)[] settings, string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(typeof(RankedServerOptions).Assembly.Location);
        foreach (string argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (string key in start.Environment.Keys.ToArray())
        {
            if (key.StartsWith("Ranked", StringComparison.OrdinalIgnoreCase))
            {
                start.Environment.Remove(key);
            }
        }

        start.Environment["Ranked__DatabasePath"] = path;
        foreach (var (name, value) in settings)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
