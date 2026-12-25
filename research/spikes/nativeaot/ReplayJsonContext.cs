using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrecisionArena.Simulation;

namespace PrecisionArena.Research.NativeAot;

/// <summary>
/// Spike copy of the replay format's settings on a source-generated context, which needs no reflection at run time.
/// <c>shared/Simulation</c> keeps its reflection-based <see cref="ReplaySerializer"/>.
/// </summary>
[JsonSerializable(typeof(ReplayRecord))]
internal sealed partial class ReplayJsonContext : JsonSerializerContext
{
    public static ReplayJsonContext Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            MaxDepth = 16,
            AllowDuplicateProperties = false,
        };
        // The non-generic JsonStringEnumConverter builds its converters at run time, so each enum is named here.
        options.Converters.Add(new JsonStringEnumConverter<ShotStatus>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<RejectReason>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<AbortReason>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<RoundState>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<TargetMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new SeedConverter());
        return new ReplayJsonContext(options);
    }

    private sealed class SeedConverter : JsonConverter<ulong>
    {
        public override ulong Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String
            && ulong.TryParse(reader.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed)
                ? seed
                : throw new JsonException("seed must be a decimal string or null");

        public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}
