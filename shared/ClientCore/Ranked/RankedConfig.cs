using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>The endpoint and build identity selected before requesting a Steam ticket.</summary>
public sealed partial record RankedConfig(RankedServerEndpoint Endpoint, string BuildId)
{
    private const int MaxBytes = 4096;
    private sealed record ConfigFile(string Host, int Port, string Pin, string BuildId);

    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(ConfigFile))]
    private sealed partial class ConfigJsonContext : JsonSerializerContext;

    private static readonly ConfigJsonContext Json = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    });

    public static RankedConfig Read(string executableDirectory, string? editorCertificateDirectory)
    {
        var path = Path.Combine(editorCertificateDirectory ?? executableDirectory, "ranked_server.json");
        using var file = File.OpenRead(path);
        return ReadStream(file);
    }

    public static RankedConfig ReadPinned(string executableDirectory, PackageTrust trust)
    {
        using var directory = new PackageDirectory(executableDirectory);
        using var file = directory.Read("ranked_server.json");
        var config = ReadStream(file);
        trust.RequireEndpoint(config);
        return config;
    }

    private static RankedConfig ReadStream(Stream file)
    {
        Span<byte> bytes = stackalloc byte[MaxBytes + 1];
        int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return Parse(bytes[..count]);
    }

    public static RankedConfig Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes)
        {
            throw new InvalidDataException("Ranked configuration exceeds 4096 bytes.");
        }

        ConfigFile? config;
        try
        {
            config = JsonSerializer.Deserialize(utf8, Json.ConfigFile);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Invalid ranked configuration JSON.");
        }

        if (config is null || !IsHost(config.Host) || config.Port is < 1 or > 65535
            || config.Pin.Length != 64 || !config.Pin.All(char.IsAsciiHexDigitLower)
            || config.BuildId.Length is < 1 or > PayloadLimits.MaxStringLength
            || config.BuildId.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            throw new InvalidDataException("Invalid ranked endpoint or build ID.");
        }

        return new RankedConfig(new RankedServerEndpoint(config.Host, config.Port, config.Pin), config.BuildId);
    }

    private static bool IsHost(string host)
    {
        // TryParse also accepts shorthand, octal and hexadecimal. Require the canonical dotted decimal form.
        if (IPAddress.TryParse(host, out var address))
        {
            return address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == host;
        }

        // A malformed all-numeric address must not be reinterpreted as a DNS name.
        return host.Length <= 253 && host.Any(c => char.IsAsciiLetter(c) || c == '-')
            && host.Split('.').All(label => label.Length is >= 1 and <= 63
                && label[0] != '-' && label[^1] != '-'
                && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }
}
