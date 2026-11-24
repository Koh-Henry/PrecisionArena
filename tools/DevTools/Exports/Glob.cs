using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PrecisionArena.DevTools;

/// <summary>
/// Path patterns with <c>/</c> separators: <c>*</c> matches within one segment, <c>**</c> across segments
/// (<c>**/</c> also matches no segment), <c>?</c> one character. Matching ignores case. Non-backtracking,
/// so hostile paths from a PCK cost linear time.
/// </summary>
public sealed class Glob
{
    private readonly Regex _regex;

    public Glob(string pattern)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        Pattern = pattern;
        _regex = new Regex(ToRegex(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline);
    }

    public string Pattern { get; }

    public static bool AnyMatch(IEnumerable<Glob> globs, string path) => globs.Any(g => g.IsMatch(path));

    public static IReadOnlyList<Glob> All(IEnumerable<string> patterns) => patterns.Select(p => new Glob(p)).ToList();

    public bool IsMatch(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _regex.IsMatch(path);
    }

    private static string ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                bool slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                sb.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*')
            {
                sb.Append("[^/]*");
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        return sb.Append(@"\z").ToString();
    }
}

/// <summary>Relative export paths: <c>/</c> separators, no empty, <c>.</c> or <c>..</c> segment, no root, drive or backslash.</summary>
public static class ExportPaths
{
    public const string ResPrefix = "res://";

    public static bool IsSafeRelative(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal) || path.Any(char.IsControl))
        {
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A PCK directory path as <c>res://…</c>; null when it would escape the resource root.</summary>
    public static string? ToResPath(string stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        string relative = stored.StartsWith(ResPrefix, StringComparison.Ordinal) ? stored[ResPrefix.Length..] : stored;
        return IsSafeRelative(relative) ? ResPrefix + relative : null;
    }
}
