using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.ClientCore;

/// <summary>Local Steam lookups for the active ranked view.</summary>
public interface ISteamSocial
{
    /// <summary>An empty list is a successful lookup. Unavailable lists fail with InvalidOperationException.</summary>
    Task<ulong[]> GetImmediateFriendsAsync(CancellationToken token);

    /// <summary>Returns null when Steam cannot supply a name in time.</summary>
    Task<string?> GetNameAsync(ulong steamId, CancellationToken token);
}

public static class PlayerLabels
{
    public static bool IsUnknown(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Equals("[unknown]", StringComparison.OrdinalIgnoreCase);

    /// <summary>Single-line plain text. The view must render this literally, including any markup characters.</summary>
    public static string For(ulong id, string? name)
    {
        var label = new StringBuilder();
        foreach (Rune rune in (name ?? "").EnumerateRunes())
        {
            // Drop malformed UTF-16, line breaks and bidi controls. Keep joiners in names and emoji.
            if (rune == Rune.ReplacementChar || Rune.IsControl(rune)
                || rune.Value is 0x2028 or 0x2029 or 0x061c or 0x200e or 0x200f
                    or >= 0x202a and <= 0x202e or >= 0x2066 and <= 0x2069)
            {
                continue;
            }

            label.Append(rune);
        }

        string text = label.ToString().Trim();
        return IsUnknown(text) ? FormattableString.Invariant($"Player · {id % 10000:D4}") : text;
    }
}
