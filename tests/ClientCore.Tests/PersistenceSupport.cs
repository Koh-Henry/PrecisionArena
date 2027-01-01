using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>In-memory <see cref="IFileStore"/> with fault injection: <see cref="Fault"/> gets (operation, path) and may return an exception to throw.</summary>
internal sealed class MemoryFileStore : IFileStore
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Operations { get; } = new();

    public Func<string, string, Exception?>? Fault { get; set; }

    public bool Exists(string path) => Files.ContainsKey(path);

    public long Length(string path) => Files[path].Length;

    public byte[] ReadAllBytes(string path)
    {
        Hit("read", path);
        return Files[path].ToArray();
    }

    public void WriteFlushed(string path, byte[] bytes)
    {
        Hit("write", path);
        Files[path] = bytes.ToArray();
    }

    public void Replace(string source, string destination, string backup)
    {
        Hit("replace", destination);
        if (!Files.ContainsKey(destination))
        {
            throw new FileNotFoundException(destination);
        }

        Files[backup] = Files[destination];
        Files[destination] = Files[source];
        Files.Remove(source);
    }

    public void Move(string source, string destination, bool overwrite)
    {
        Hit("move", destination);
        if (!overwrite && Files.ContainsKey(destination))
        {
            throw new IOException("exists");
        }

        Files[destination] = Files[source];
        Files.Remove(source);
    }

    public void Copy(string source, string destination)
    {
        Hit("copy", destination);
        Files[destination] = Files[source].ToArray();
    }

    public void Delete(string path)
    {
        Hit("delete", path);
        Files.Remove(path);
    }

    public IReadOnlyList<string> List(string directory, string pattern)
    {
        Hit("list", directory);
        return Files.Keys
            .Where(k => Path.GetDirectoryName(k) == directory && FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(k)))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    public void CreateDirectory(string path) => Hit("mkdir", path);

    private void Hit(string operation, string path)
    {
        Operations.Add($"{operation} {Path.GetFileName(path)}");
        if (Fault?.Invoke(operation, path) is { } exception)
        {
            throw exception;
        }
    }
}

internal static class Summaries
{
    public static readonly string StaticHash = RulesetHash.Compute(Ruleset.StaticClickV1);

    /// <summary>A valid summary; <paramref name="hits"/> sets score, accuracy and acquisition consistently.</summary>
    public static PracticeSummary Make(long roundId, int hits = 1, int misses = 0, string terminal = "completed", string mode = "static", string? hash = null)
    {
        if (!PracticeModes.TryParseHistoryName(mode, out PracticeMode practice))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Ruleset rules = RulesetCatalog.PresetFor(practice);
        return new PracticeSummary(
            roundId,
            new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero).AddMinutes(roundId).UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            "LocalPractice",
            terminal,
            terminal == "completed" ? null : "menu",
            null,
            RulesetCatalog.PresetIdFor(practice),
            mode,
            hash ?? RulesetHash.Compute(rules),
            rules.RulesetVersion,
            1,
            "mouse",
            rules.TargetRadius,
            rules.LifetimeTicks,
            hits,
            misses,
            3,
            0,
            hits * 100,
            hits + misses == 0 ? 0 : hits * 10_000 / (hits + misses),
            hits == 0 ? null : 10,
            hits == 0 ? null : 10_000L);
    }
}
