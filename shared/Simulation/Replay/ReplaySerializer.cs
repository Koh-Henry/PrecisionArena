using System;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.Simulation;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ReplayRecord))]
internal sealed partial class ReplayJsonContext : JsonSerializerContext;

public static class ReplaySerializer
{
    public const int MaxBytes = 4 * 1024 * 1024;

    private static readonly ReplayJsonContext Json = new(CreateOptions());

    public static string Serialize(ReplayRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(record, Json.ReplayRecord);
    }

    public static ReplayRecord Deserialize(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes)
        {
            throw new InvalidReplayException($"replay: input is {utf8.Length} bytes, the limit is {MaxBytes}");
        }

        return JsonSerializer.Deserialize(utf8, Json.ReplayRecord)
            ?? throw new JsonException("replay: the payload is null");
    }

    public static ReplayRecord Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        int byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxBytes)
        {
            throw new InvalidReplayException($"replay: input is {byteCount} bytes, the limit is {MaxBytes}");
        }

        return Deserialize(Encoding.UTF8.GetBytes(json));
    }

    /// <summary>A new options instance with the replay format's settings.</summary>
    public static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            NewLine = "\n",
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            MaxDepth = 16,
            AllowDuplicateProperties = false,
        };
        // The server also uses these options for its larger RankedRoundRecord. Bind the
        // generated context only on our private instance so the server can resolve its own types.
        options.Converters.Add(new JsonStringEnumConverter<ShotStatus>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<RejectReason>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<AbortReason>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<RoundState>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<TargetMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new SeedConverter());
        return options;
    }

    /// <summary>Writes a ulong as a decimal string and accepts only plain decimal digits.</summary>
    private sealed class SeedConverter : JsonConverter<ulong>
    {
        public override ulong Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException("seed must be a decimal string or null");
            }

            string? text = reader.GetString();
            if (text is null
                || !ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed))
            {
                throw new JsonException("seed must contain only decimal digits and fit in 64 bits");
            }

            return seed;
        }

        public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}
