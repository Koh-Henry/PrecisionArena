using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PrecisionArena.ClientCore;

/// <summary>Public constants compiled into one export. The install cannot select its own key or destination.</summary>
public sealed record PackageTrust(string BuildId, string Kind, string PublicKey, string EndpointDigest)
{
    internal void RequireEndpoint(RankedConfig config)
    {
        var address = config.Endpoint;
        var text = FormattableString.Invariant($"{address.Host}|{address.Port}|{address.CertificatePin}");
        if (Kind == "offline" || config.BuildId != BuildId ||
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(text))) != EndpointDigest)
            throw new InvalidDataException("Ranked configuration does not belong to this build.");
    }
}

public sealed record PackageEntry(string Path, long Length, string Digest);

/// <summary>Version 1 is the exact NativeAOT playtest layout. No text supplied by a manifest becomes a path.</summary>
public sealed record PackageManifest(IReadOnlyList<PackageEntry> Files, bool WrongVersion)
{
    public const string Name = "package.manifest";
    public const string Signature = "package.sig";
    public const string Policy = "pa_policy.dll";
    public const string Library = "data_PrecisionArena.Client_windows_x86_64";
    public const string Client = Library + "/PrecisionArena.Client.dll";
    public const int MaxBytes = 4096;
    public const int SignatureBytes = 64;
    public const long MaxTotal = 256L << 20;

    public static string[] Paths(string kind)
    {
        string[] common = ["PrecisionArena.exe", "PrecisionArena.pck", Client, Policy,
            "HOW-TO-PLAYTEST.txt", "Run with diagnostics.bat", "THIRD-PARTY-NOTICES.txt"];
        string[] paths = kind switch
        {
            "offline" => common,
            "loopback" or "hosted" => [.. common, "ranked_server.json", "steam_api64.dll", "steam_appid.txt"],
            _ => throw new InvalidDataException("Unknown package kind."),
        };
        Array.Sort(paths, StringComparer.Ordinal);
        return paths;
    }

    public static long Limit(string path) => path switch
    {
        "PrecisionArena.exe" => 128L << 20,
        Client or "PrecisionArena.pck" => 64L << 20,
        "ranked_server.json" => 4096,
        "steam_appid.txt" => 3,
        _ => 4L << 20,
    };

    private static string Header(PackageTrust trust, byte[] key)
    {
        if (trust.BuildId.Length is < 1 or > 64 || !trust.BuildId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidDataException("Invalid build ID.");
        string id = Convert.ToHexStringLower(SHA256.HashData(key));
        return $"PrecisionArena|win-x64|1|{trust.BuildId}|{trust.Kind}|policy-1|abi-1|{id}";
    }

    public static byte[] Create(PackageTrust trust, string directory)
    {
        var text = new StringBuilder(Header(trust, Convert.FromBase64String(trust.PublicKey))).Append('\n');
        long total = 0;
        foreach (string path in Paths(trust.Kind))
        {
            using var source = File.OpenRead(Path.Combine(directory, path));
            long length = source.Length;
            if (length < 1 || length > Limit(path) || (total += length) > MaxTotal)
                throw new InvalidDataException("File outside package budget.");
            string digest = Convert.ToHexStringLower(SHA256.HashData(source));
            text.Append(FormattableString.Invariant($"{path}|{length}|{digest}\n"));
        }
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    public static PackageManifest Authenticate(PackageTrust trust, byte[] bytes, byte[] signature)
    {
        if (bytes.Length is 0 or > MaxBytes || signature.Length != SignatureBytes)
            throw new InvalidDataException("Invalid manifest or signature length.");

        byte[] key = Convert.FromBase64String(trust.PublicKey);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out int read);
        if (read != key.Length || verifier.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            !verifier.VerifyData(bytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Unauthenticated package.");

        string[] lines = Encoding.ASCII.GetString(bytes).Split('\n');
        string[] fields = lines[0].Split('|');
        if (fields.Length != 8) throw new InvalidDataException("Invalid package header.");
        var signed = trust with { BuildId = fields[3], Kind = fields[4] };
        if (lines[0] != Header(signed, key)) throw new InvalidDataException("Unsupported package header.");
        string[] paths = Paths(signed.Kind);
        if (lines.Length != paths.Length + 2 || lines[^1] != "") throw new InvalidDataException("Incomplete inventory.");

        var files = new PackageEntry[paths.Length];
        long total = 0;
        for (int i = 0; i < paths.Length; i++)
        {
            string[] row = lines[i + 1].Split('|');
            if (row.Length != 3 || row[0] != paths[i] || row[1].StartsWith('0') ||
                !long.TryParse(row[1], NumberStyles.None, CultureInfo.InvariantCulture, out long count) ||
                count < 1 || count > Limit(paths[i]) || (total += count) > MaxTotal ||
                row[2].Length != 64 || !row[2].All(char.IsAsciiHexDigitLower))
                throw new InvalidDataException("Unexpected inventory entry.");
            files[i] = new PackageEntry(paths[i], count, row[2]);
        }
        return new PackageManifest(Array.AsReadOnly(files), signed != trust);
    }
}
