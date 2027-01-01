using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PrecisionArena.Server;

/// <summary>Local commands after the leading admin argument. Parse before accessing the database.</summary>
public static class AdminCommand
{
    public static int Run(string[] args, string databasePath, TextWriter output, TextWriter error)
    {
        string failure = "Ranked command failed. Check Ranked:DatabasePath and the database.";
        try
        {
            int exit;
            switch (args)
            {
                case ["stats"]:
                    return AdminInspection.Stats(databasePath, output);
                case ["verify", "all" or "--all"]:
                    return AdminInspection.Verify(databasePath, null, output, error);
                case ["verify", var id] when TryRoundId(id, out long roundId):
                    return AdminInspection.Verify(databasePath, roundId, output, error);
                case ["invalidate", var round, "--undo"] when TryRoundId(round, out long restoreId):
                    exit = Changes().UndoInvalidation(restoreId);
                    break;
                case ["invalidate", var round, var reason] when TryRoundId(round, out long hideId)
                    && ValidReason(reason) && !reason.StartsWith("--", StringComparison.Ordinal):
                    exit = Changes().Invalidate(hideId, reason);
                    break;
                case ["block", var player] when IsSteamId(player):
                    exit = Changes().Block(player);
                    break;
                case ["block", var player, var note] when IsSteamId(player) && ValidReason(note):
                    exit = Changes().Block(player, note);
                    break;
                case ["unblock", var player] when IsSteamId(player):
                    exit = Changes().Unblock(player);
                    break;
                case ["forget", var target] when IsSteamId(target):
                    exit = Changes().Forget(target, confirm: false);
                    break;
                case ["forget", var target, "--confirm"] when IsSteamId(target):
                    failure = "Erasure failed. Stop the server and check Ranked:DatabasePath.";
                    exit = Changes().Forget(target, confirm: true);
                    break;
                case ["backup", var path] when HasText(path):
                    failure = "Backup failed. Check Ranked:DatabasePath, database integrity and the new destination.";
                    Changes().Backup(path);
                    return 0;
                default:
                    return Usage(error);
            }

            if (exit != 0)
            {
                error.WriteLine("Ranked command target not found.");
            }

            return exit;
        }
        catch (Exception)
        {
            // Exceptions can contain paths, SQL parameters or replay data.
            error.WriteLine(failure);
            return 1;
        }

        AdminChanges Changes()
        {
            // Reject typos before creating even a maintenance lock or a backup reservation.
            if (!File.Exists(databasePath))
            {
                throw new FileNotFoundException();
            }

            return new AdminChanges(new RankedDatabase(databasePath), output);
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
        !string.IsNullOrWhiteSpace(text) && text.Length <= 200 && !text.Any(char.IsControl);

    private static int Usage(TextWriter error)
    {
        error.WriteLine("Usage: PrecisionArena.Server admin stats | verify <roundId|all|--all> | invalidate <roundId> <reason|--undo> | " +
            "block <steamId> [reason] | unblock <steamId> | forget <steamId> [--confirm] | backup <path>");
        return 2;
    }
}
