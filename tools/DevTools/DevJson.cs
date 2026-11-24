using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.DevTools;

/// <summary>One JSON style for every DevTools file: camelCase, indented, LF, strict on read.</summary>
public static class DevJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 16,
    };

    public static void Write<T>(string path, T value)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(value, Options) + "\n");
    }

    /// <summary>Reads a size-limited, strictly parsed document; throws <see cref="InvalidDataException"/> on any problem.</summary>
    public static T Read<T>(string path, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var info = new FileInfo(path);
        if (info.Length > maxBytes)
        {
            throw new InvalidDataException($"{path} is larger than {maxBytes} bytes");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) ?? throw new InvalidDataException($"{path} holds null");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }
}
