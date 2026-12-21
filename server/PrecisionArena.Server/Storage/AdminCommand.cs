using System;
using System.Globalization;
using System.IO;

namespace PrecisionArena.Server;

/// <summary>Local commands after the leading admin argument. Parse before accessing the database.</summary>
public static class AdminCommand
{
    public static int Run(string[] args, string databasePath, TextWriter output, TextWriter error)
    {
        try
        {
            return args switch
            {
                ["stats"] => AdminInspection.Stats(databasePath, output),
                ["verify", "all"] => AdminInspection.Verify(databasePath, null, output, error),
                ["verify", var id] when TryRoundId(id, out long roundId)
                    => AdminInspection.Verify(databasePath, roundId, output, error),
                _ => Usage(error),
            };
        }
        catch (Exception)
        {
            // Exceptions can contain paths, SQL parameters or replay data.
            error.WriteLine("Ranked command failed. Check Ranked:DatabasePath and the database.");
            return 1;
        }
    }

    // TryParse accepts trailing NULs even with NumberStyles.None. Direct callers must supply digits only.
    private static bool TryRoundId(string text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && !text.EndsWith('\0');

    private static int Usage(TextWriter error)
    {
        error.WriteLine("Usage: PrecisionArena.Server admin stats | verify <roundId|all>");
        return 2;
    }
}
