using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.Protocol;

public readonly record struct RankedDecodeResult<T>(T? Message, string? Error) where T : class
{
    public bool Ok => Error is null;
}

/// <summary>JSON text frames for the ranked connection. Decoding never throws.</summary>
public static class RankedCodec
{
    private static readonly string FrameTooLarge = $"frame exceeds {RankedProtocol.MaxFrameBytes} bytes";

    private static readonly JsonSerializerOptions Options = new()
    {
        TypeInfoResolver = RankedJsonContext.Default,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = RankedProtocol.MaxDepth,
        AllowDuplicateProperties = false,
    };

    public static byte[] Encode(RankedClientMessage message) =>
        JsonSerializer.SerializeToUtf8Bytes<RankedClientMessage>(message, Options);

    public static byte[] Encode(RankedServerMessage message) =>
        JsonSerializer.SerializeToUtf8Bytes<RankedServerMessage>(message, Options);

    public static RankedDecodeResult<RankedClientMessage> DecodeClient(ReadOnlySpan<byte> utf8) =>
        Decode<RankedClientMessage>(utf8, RankedPayloadLimits.Validate);

    public static RankedDecodeResult<RankedServerMessage> DecodeServer(ReadOnlySpan<byte> utf8) =>
        Decode<RankedServerMessage>(utf8, RankedPayloadLimits.Validate);

    private static RankedDecodeResult<T> Decode<T>(ReadOnlySpan<byte> utf8, Func<T?, string?> validate) where T : class
    {
        if (utf8.Length > RankedProtocol.MaxFrameBytes)
            return new(null, FrameTooLarge);
        try
        {
            var message = JsonSerializer.Deserialize<T>(utf8, Options);
            var error = validate(message);
            return error is null ? new(message, null) : new(null, error);
        }
        catch (JsonException e)
        {
            return new(null, e.Message);
        }
        catch (NotSupportedException e)
        {
            return new(null, e.Message);
        }
    }
}
