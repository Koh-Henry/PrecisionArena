using System;
using System.Globalization;
using System.Linq;
using System.IO;
using Microsoft.Extensions.Configuration;

namespace PrecisionArena.Server;

/// <summary>Local commands after the leading admin argument. Parse before accessing the database.</summary>
public static class AdminCommand
{
    public static int Run(
        string[] args, string databasePath, TextWriter output, TextWriter error, IConfiguration? reviewSettings = null)
    {
        try
        {
            switch (args)
            {
                case ["stats"]:
                    return AdminInspection.Stats(databasePath, output);
                case ["verify", "all" or "--all"]:
                    return AdminInspection.Verify(databasePath, null, output, error);
                case ["verify", var id] when TryRoundId(id, out long roundId):
                    return AdminInspection.Verify(databasePath, roundId, output, error);
                case ["review", "all" or "--all"]:
                    return AdminReview.Run(databasePath, null, reviewSettings, output, error);
                case ["review", var id] when TryRoundId(id, out long roundId):
                    return AdminReview.Run(databasePath, roundId, reviewSettings, output, error);
                case ["invalidate", var round, var reason] when TryRoundId(round, out _)
                    && (reason == "--undo" || (ValidReason(reason) && !reason.StartsWith("--", StringComparison.Ordinal))):
                case ["block" or "unblock" or "forget", var steam] when IsSteamId(steam):
                case ["block", var player, var note] when IsSteamId(player) && ValidReason(note):
                case ["forget", var target, "--confirm"] when IsSteamId(target):
                case ["backup", var path] when HasText(path):
                    // Reject typos before creating even a maintenance lock or a backup reservation.
                    if (!File.Exists(databasePath))
                    {
                        throw new FileNotFoundException();
                    }

                    int exit = AdminChanges.Run(new RankedDatabase(databasePath), args, output);
                    if (exit != 0)
                    {
                        error.WriteLine("Ranked command target not found.");
                    }

                    return exit;
                default:
                    return Usage(error);
            }
        }
        catch (Exception)
        {
            // Exceptions can contain paths, SQL parameters or replay data.
            error.WriteLine(args switch
            {
                ["forget", _, "--confirm"] => "Erasure failed. Stop the server and check Ranked:DatabasePath.",
                ["backup", _] => "Backup failed. Check Ranked:DatabasePath, database integrity and the new destination.",
                _ => "Ranked command failed. Check Ranked:DatabasePath and the database.",
            });
            return 1;
        }
    }

    // TryParse accepts trailing NULs even with NumberStyles.None. Direct callers must supply digits only.
    private static bool TryRoundId(string text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && !text.EndsWith('\0');

    private static bool IsSteamId(string text) =>
        ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
        && id > 0 && text == id.ToString(CultureInfo.InvariantCulture);

    private static bool HasText(string text) => !string.IsNullOrWhiteSpace(text) && !text.Contains('\0');

    private static bool ValidReason(string text) =>
        text.Length <= 200 && HasText(text) && !text.Any(char.IsControl);

    private static int Usage(TextWriter error)
    {
        error.WriteLine("Usage: PrecisionArena.Server admin stats | verify <roundId|all|--all> | review <roundId|all|--all> | " +
            "invalidate <roundId> <reason|--undo> | block <steamId> [reason] | unblock <steamId> | " +
            "forget <steamId> [--confirm] | backup <path>");
        return 2;
    }
}
