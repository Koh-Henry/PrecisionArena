using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace PrecisionArena.ClientCore;

public enum Observation : uint { Match, NotApplicable, Unreadable, Changed, WrongVersion, Missing }
public enum RepairGroup : uint { None, Core, Ranked, Protection }
public enum RepairAction : uint { None, ExtractGame, RestoreRanked, ExtractMatchingPackage }
public sealed record RepairRecommendation(RepairGroup Group, Observation Reason, RepairAction Action);

/// <summary>The bootstrap owns observations and the claim. Only the optional recommendation comes from the DLL.</summary>
public static class PackageInspection
{
    public static ProtectionStatus Check(string directory, PackageTrust trust, CancellationToken token)
    {
        try
        {
            using var root = new PackageDirectory(directory);
            var inventory = PackageManifest.Authenticate(trust,
                ReadSmall(root, PackageManifest.Name, PackageManifest.MaxBytes),
                ReadSmall(root, PackageManifest.Signature, PackageManifest.SignatureBytes));
            if (inventory.WrongVersion)
                return new(ProtectionState.Degraded, "signed", "wrong_version") { Claim = "files_changed" };
            return Inspect(root, inventory, trust.Kind, token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or CryptographicException or FormatException or NotSupportedException)
        {
            return new(ProtectionState.Failed, "signed", "unavailable");
        }
    }

    private static byte[] ReadSmall(PackageDirectory root, string path, int limit)
    {
        using var file = root.Read(path);
        if (file.Length < 1 || file.Length > limit) throw new InvalidDataException();
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static ProtectionStatus Inspect(PackageDirectory root, PackageManifest manifest, string kind, CancellationToken token)
    {
        var core = Observation.Match;
        var ranked = kind == "offline" ? Observation.NotApplicable : Observation.Match;
        var protection = Observation.Match;
        var library = Observe(() => { root.HoldLibrary(); return Observation.Match; });
        var policy = manifest.Files.Single(f => f.Path == PackageManifest.Policy);
        byte[] buffer = new byte[128 * 1024];
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file == policy) continue;
            var observation = file.Path == PackageManifest.Client && library != Observation.Match ? library :
                Observe(() =>
                {
                    using var stream = root.Read(file.Path);
                    return Compare(file, stream, buffer, token);
                });
            if (file.Path is "steam_api64.dll" or "steam_appid.txt" or "ranked_server.json")
                ranked = Worst(ranked, observation);
            else
                core = Worst(core, observation);
        }

        core = Worst(core, Observe(() => Unexpected(root.Root, "", manifest, token)));
        if (library == Observation.Match)
            core = Worst(core, Observe(() => Unexpected(root.Root, PackageManifest.Library, manifest, token)));

        RepairRecommendation? repair = null;
        protection = Observe(() =>
        {
            using var locked = root.Read(policy.Path);
            var observed = Compare(policy, locked, buffer, token);
            if (observed != Observation.Match) return observed;
            token.ThrowIfCancellationRequested();
            // The handle denies writes and deletion until the fixed, verified module has been released.
            repair = NativePolicy.Evaluate(Path.Combine(root.Root, PackageManifest.Policy), core, ranked);
            return repair is null ? Observation.Unreadable : Observation.Match;
        });

        var worst = Worst(core, Worst(ranked, protection));
        string claim = worst switch
        {
            Observation.Match or Observation.NotApplicable => "files_match",
            Observation.Unreadable => "check_unavailable",
            _ => "files_changed",
        };
        return new(claim == "files_match" ? ProtectionState.Active : ProtectionState.Degraded,
            "signed", worst.ToString()) { Claim = claim, Repair = repair };
    }

    private static Observation Worst(Observation a, Observation b) => a > b ? a : b;

    private static Observation Observe(Func<Observation> inspect)
    {
        try { return inspect(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Observation.Missing; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return Observation.Unreadable; }
    }

    private static Observation Compare(PackageEntry file, Stream stream, byte[] buffer, CancellationToken token)
    {
        if (stream.Length != file.Length) return Observation.Changed;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long remaining = file.Length; remaining > 0;)
        {
            token.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (read == 0) return Observation.Unreadable;
            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset()) == file.Digest ? Observation.Match : Observation.Changed;
    }

    private static Observation Unexpected(string root, string folder, PackageManifest manifest, CancellationToken token)
    {
        int count = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(Path.Combine(root, folder)))
        {
            token.ThrowIfCancellationRequested();
            if (++count > 256) return Observation.Unreadable;
            string name = Path.GetFileName(path);
            if (Path.GetExtension(name).ToLowerInvariant() is not (".exe" or ".dll" or ".com" or ".bat"
                or ".cmd" or ".ps1" or ".scr" or ".ocx" or ".cpl" or ".vbs" or ".js" or ".msi")) continue;
            var relative = folder.Length == 0 ? name : folder + "/" + name;
            if (!manifest.Files.Any(f => f.Path == relative)) return Observation.Changed;
        }
        return Observation.Match;
    }
}
