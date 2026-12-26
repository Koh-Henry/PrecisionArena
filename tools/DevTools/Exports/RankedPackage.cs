using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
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
        => Compare(archive, baseline, buildId, steamApiSha256, expected, null, null);

    internal static IReadOnlyList<Violation> CheckSigned(string archive, string baseline, PackageTrust trust,
        string policySha256, RankedServerEndpoint? expected, string steamApiSha256 = SteamApiSha256)
        => Compare(archive, baseline, trust.BuildId, steamApiSha256, expected, trust, policySha256);

    private static IReadOnlyList<Violation> Compare(string archive, string baseline, string buildId,
        string steamApiSha256, RankedServerEndpoint? expected, PackageTrust? trust, string? policySha256)
    {
        using var source = ZipFile.OpenRead(baseline);
        using var package = ZipFile.OpenRead(archive);
        var violations = new List<Violation>();
        var game = Index(source, violations);
        var files = Index(package, violations);
        IEnumerable<string> required = game.Keys.Concat(Additions);
        if (trust is not null)
        {
            if (violations.Count != 0) return violations;
            if (!game.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(["PrecisionArena.exe", "PrecisionArena.pck", PackageManifest.Client]))
                return [new("files.baseline", "", "expected a preserved NativeAOT export")];
            if (!Approved(trust.Kind, expected))
                return [new("ranked.endpoint", "", "endpoint and signed package kind disagree")];
            try
            {
                var manifest = PackageManifest.Authenticate(trust,
                    ReadSmall(files, PackageManifest.Name, PackageManifest.MaxBytes),
                    ReadSmall(files, PackageManifest.Signature, PackageManifest.SignatureBytes));
                if (manifest.WrongVersion)
                    return [new("package.version", "", "unexpected build or package kind")];
                foreach (var file in manifest.Files)
                {
                    if (!files.TryGetValue(file.Path, out var entry) || file.Length != entry.Length || Digest(entry) != file.Digest)
                        return [new("package.digest", file.Path, "missing or different from signed inventory")];
                    if (file.Path == PackageManifest.Policy && file.Digest != policySha256)
                        return [new("policy.sha256", file.Path, "differs from the preserved native policy")];
                }
                required = manifest.Files.Select(f => f.Path);
            }
            catch (Exception e) when (e is InvalidDataException or CryptographicException or ArgumentException or FormatException)
            {
                return [new("package.signature", PackageManifest.Name, "invalid, missing or unauthenticated inventory")];
            }
        }
        foreach (string path in required)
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

    private static bool Approved(string kind, RankedServerEndpoint? endpoint)
    {
        if (endpoint is null) return kind == "offline";
        string host = endpoint.Host;
        bool local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
        return kind == "loopback" ? local : kind == "hosted" && !local && host != "0.0.0.0";
    }

    private static byte[] ReadSmall(Dictionary<string, ZipArchiveEntry> files, string name, int limit)
    {
        if (!files.Remove(name, out var entry) || entry.Length < 1 || entry.Length > limit)
            throw new InvalidDataException();
        using var stream = entry.Open();
        byte[] bytes = new byte[entry.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static Dictionary<string, ZipArchiveEntry> Index(ZipArchive zip, List<Violation> violations)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName;
            int mode = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((entry.ExternalAttributes & (int)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                || mode is not (0 or 0x8000) || path.Contains('\\') || path.Contains(':')
                || path.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.')))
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
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        for (long left = entry.Length; left > 0;)
        {
            int count = stream.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
            if (count == 0) throw new InvalidDataException("Truncated ZIP entry.");
            hash.AppendData(buffer, 0, count);
            left -= count;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException("Oversized ZIP entry.");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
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
