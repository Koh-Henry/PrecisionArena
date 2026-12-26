using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using PrecisionArena.ClientCore;

namespace PrecisionArena.DevTools;

/// <summary>Compare the finished package with the checked, SHA-256 verified release export.</summary>
public static class RankedPackage
{
    // Valve's win64 redistributable in docs/toolchain-manifest.md.
    private const string SteamApiSha256 = "e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d";
    private static readonly string[] Additions =
        ["HOW-TO-PLAYTEST.txt", "Run with diagnostics.bat", "steam_api64.dll", "steam_appid.txt", "ranked_server.json", "THIRD-PARTY-NOTICES.txt"];

    public static IReadOnlyList<Violation> Check(string archive, string baseline, string buildId, RankedServerEndpoint? expected = null) =>
        Check(archive, baseline, buildId, SteamApiSha256, expected);

    internal static IReadOnlyList<Violation> Check(string archive, string baseline, string buildId, string steamApiSha256, RankedServerEndpoint? expected = null)
    {
        using var source = ZipFile.OpenRead(baseline);
        using var package = ZipFile.OpenRead(archive);
        var violations = new List<Violation>();
        var game = Index(source, violations);
        var files = Index(package, violations);
        foreach (string path in game.Keys.Concat(Additions))
        {
            if (!files.Remove(path, out var entry))
            {
                violations.Add(new Violation("files.missing", path, "missing from the package"));
            }
            else if (game.TryGetValue(path, out var original))
            {
                if (entry.Length != original.Length || Digest(entry) != Digest(original))
                {
                    violations.Add(new Violation("files.changed", path, "differs from the preserved export"));
                }
            }
            else if (path == "steam_api64.dll" && Digest(entry) != steamApiSha256)
            {
                violations.Add(new Violation("steam.sha256", path, "does not match the pinned Steamworks SDK SHA-256"));
            }
            else if (path == "steam_appid.txt" && !ReadText(entry).SequenceEqual("480"u8))
            {
                violations.Add(new Violation("steam.appId", path, "expected App ID 480"));
            }
            else if (path == "ranked_server.json")
            {
                try
                {
                    RankedConfig config = RankedConfig.Parse(ReadText(entry));
                    if (expected is not null && config.Endpoint != expected)
                    {
                        violations.Add(new Violation("ranked.endpoint", path, "does not match the approved endpoint"));
                    }

                    if (config.BuildId != buildId)
                    {
                        violations.Add(new Violation("ranked.buildId", path, "does not match the preserved build"));
                    }
                }
                catch (InvalidDataException ex)
                {
                    violations.Add(new Violation("ranked.config", path, ex.Message));
                }
            }
        }

        foreach (string extra in files.Keys)
        {
            violations.Add(new Violation("files.unexpected", extra, "not in the export or allowed additions"));
        }

        return violations;
    }

    private static Dictionary<string, ZipArchiveEntry> Index(ZipArchive zip, List<Violation> violations)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName;
            if (path.Contains('\\') || path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".."))
            {
                violations.Add(new Violation("files.path", path, "expected a relative ZIP file path"));
            }
            else if (!names.Add(path))
            {
                violations.Add(new Violation("files.duplicate", path, "duplicate or case alias"));
            }
            else
            {
                files.Add(path, entry);
            }
        }

        return files;
    }

    private static string Digest(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static ReadOnlySpan<byte> ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        // Read at most one byte beyond the game's 4096-byte configuration limit.
        byte[] buffer = new byte[4097];
        int count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return buffer.AsSpan(0, count);
    }
}
