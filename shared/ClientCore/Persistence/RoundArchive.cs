using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace PrecisionArena.ClientCore;

/// <summary>Temp-then-move and ordinal retention for timestamped replay and diagnostics files.</summary>
internal static class RoundArchive
{
    internal static SaveResult Save(IFileStore files, string directory, DateTimeOffset at, long roundId, byte[] bytes, int keep)
    {
        if (roundId < 0)
        {
            return SaveResult.Failed("a round ID must be non-negative");
        }

        string stamp = at.UtcDateTime.ToString(FileStoreExtensions.StampFormat, CultureInfo.InvariantCulture);
        string path = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{stamp}-{roundId}.json"));
        string temp = path + ".tmp";
        try
        {
            files.CreateDirectory(directory);
            files.WriteFlushed(temp, bytes);
            files.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            files.TryDeleteTemp(temp);
            return SaveResult.Failed(ex.Message);
        }

        try
        {
            // List already orders by name, including the round ID for equal timestamps.
            foreach (string old in files.List(directory, "*.json").Where(IsRoundFile).SkipLast(keep))
            {
                files.Delete(old);
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Ok with { Warning = "Could not prune older files: " + ex.Message };
        }
    }

    private static bool IsRoundFile(string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
        int separator = name.IndexOf('-');
        if (separator != FileStoreExtensions.StampFormat.Length || !name.EndsWith(".json", StringComparison.Ordinal)
            || !FileStoreExtensions.IsStamp(name[..separator]))
        {
            return false;
        }

        ReadOnlySpan<char> id = name[(separator + 1)..^5];
        return (id.Length == 1 || !id.StartsWith("0", StringComparison.Ordinal))
            && long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }
}
