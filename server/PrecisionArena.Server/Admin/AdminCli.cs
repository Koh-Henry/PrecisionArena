using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace PrecisionArena.Server;

/// <summary>
/// The owner's commands against the ranked database (spec "Admin commands"). Arguments are checked completely before the
/// database is opened, and every printed line is cleaned, because stored text and messages about it cannot be trusted.
/// </summary>
public static class AdminCli
{
    public const int Done = 0, Failed = 1, Usage = 2, UnknownId = 3, NoDatabase = 4;

    private const int MaxReason = 200;
    private const int MaxLine = 500;

    private static readonly string[] UsageLines =
    [
        "usage: admin <command>",
        "  verify <roundId> | verify --all",
        "  invalidate <roundId> <reason> | invalidate <roundId> --undo",
        "  block <steamId> [reason]",
        "  unblock <steamId>",
        "  forget <steamId> [--yes]",
        "  backup <path>",
        "  stats",
        "A reason is 1 to 200 characters without control characters.",
    ];

    public static int Run(IReadOnlyList<string> args, string databasePath, TextWriter output, TextWriter error) =>
        Run(args, databasePath, output, error, TimeSpan.FromSeconds(30));

    /// <param name="checkpointPatience">How long <c>forget</c> keeps trying to empty the log; tests shorten it.</param>
    /// <param name="forgetBatch">The most rounds <c>forget</c> deletes while it holds the write lock.</param>
    /// <param name="betweenForgetBatches">Runs while <c>forget</c> holds no lock, after each batch but the last.</param>
    internal static int Run(
        IReadOnlyList<string> args, string databasePath, TextWriter output, TextWriter error, TimeSpan checkpointPatience,
        int forgetBatch = 250, Action? betweenForgetBatches = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        Func<AdminDatabase, int>? command = Parse(args);
        if (command is null)
        {
            foreach (string line in UsageLines)
            {
                Line(error, line);
            }

            return Usage;
        }

        Line(error, "database: " + databasePath);
        try
        {
            return command(new AdminDatabase(
                RankedDatabase.OpenForAdmin(databasePath), output, error, checkpointPatience, forgetBatch, betweenForgetBatches));
        }
        catch (RankedDatabaseException e)
        {
            Line(error, e.Message);
            return NoDatabase;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            Line(error, e.Message);
            return Failed;
        }
    }

    /// <summary>Writes one line that cannot steer the terminal, cut to a readable length.</summary>
    internal static void Line(TextWriter writer, string text)
    {
        string clean = Clean(text);
        writer.WriteLine(clean.Length > MaxLine ? clean[..(MaxLine - 3)] + "..." : clean);
    }

    private static string Clean(string text) => string.Create(text.Length, text, static (to, from) =>
    {
        for (int i = 0; i < from.Length; i++)
        {
            to[i] = char.IsControl(from[i]) ? '?' : from[i];
        }
    });

    private static Func<AdminDatabase, int>? Parse(IReadOnlyList<string> args) => args.ToArray() switch
    {
        ["verify", "--all"] => db => db.VerifyAll(),
        ["verify", var id] when RoundId(id) is { } round => db => db.Verify(round),
        ["invalidate", var id, "--undo"] when RoundId(id) is { } round => db => db.Invalidate(round, null),
        ["invalidate", var id, var reason] when RoundId(id) is { } round && IsReason(reason) => db => db.Invalidate(round, reason),
        ["block", var id] when SteamId(id) is { } steam => db => db.Block(steam, null),
        ["block", var id, var reason] when SteamId(id) is { } steam && IsReason(reason) => db => db.Block(steam, reason),
        ["unblock", var id] when SteamId(id) is { } steam => db => db.Unblock(steam),
        ["forget", var id] when SteamId(id) is { } steam => db => db.Forget(steam, yes: false),
        ["forget", var id, "--yes"] when SteamId(id) is { } steam => db => db.Forget(steam, yes: true),
        ["backup", { Length: > 0 } path] => db => db.Backup(path),
        ["stats"] => db => db.Stats(),
        _ => null,
    };

    private static long? RoundId(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : null;

    private static ulong? SteamId(string text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id != 0 ? id : null;

    private static bool IsReason(string text) => text.Length is > 0 and <= MaxReason && !text.Any(char.IsControl);
}
