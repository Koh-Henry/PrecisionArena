using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class RankedCodecTests
{
    [Theory, MemberData(nameof(RankedSamples.ClientMessages), MemberType = typeof(RankedSamples))]
    public void Client_messages_round_trip(RankedClientMessage m) =>
        Assert.Equal(m, RankedCodec.DecodeClient(RankedCodec.Encode(m)).Message);

    [Theory, MemberData(nameof(RankedSamples.ServerMessages), MemberType = typeof(RankedSamples))]
    public void Server_messages_round_trip(RankedServerMessage m) =>
        Assert.Equal(m, RankedCodec.DecodeServer(RankedCodec.Encode(m)).Message);

    [Fact]
    public void Wire_v3_keeps_the_sign_in_frames()
    {
        const string hello = """
            {"type":"hello","protocolVersion":3,"buildId":"build-1","protectionStatus":"none",
             "steamId":76561198000000000,"ticket":"0a1b2c"}
            """;
        const string welcome = """
            {"type":"welcome","steamId":76561198000000000,"serverVersion":"1.0.0","boardId":"chaos_click_v1",
             "timing":{"version":1,"renderMarginTicks":2,"jitterTicks":2,"capTicks":18,"maxAgeTicks":60,
                       "pingIntervalMs":250,"pingWindow":8},
             "best":{"score":100,"misses":1,"rank":3}}
            """;
        Assert.Equal(RankedSamples.Hello(), RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(hello)).Message);
        Assert.Equal(RankedSamples.Welcome(), RankedCodec.DecodeServer(Encoding.UTF8.GetBytes(welcome)).Message);
        AssertFrame(hello, RankedCodec.Encode(RankedSamples.Hello()));
        AssertFrame(welcome, RankedCodec.Encode(RankedSamples.Welcome()));
    }

    [Fact]
    public void Wire_v3_keeps_the_shot_discriminator_and_fields()
    {
        const string frame = """{"type":"shot","roundId":1,"sequence":0,"targetId":2,"targetTick":100,"x":100,"y":30000}""";
        Assert.Equal(RankedSamples.Shot(), RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(frame)).Message);
        AssertFrame(frame, RankedCodec.Encode(RankedSamples.Shot()));
    }

    [Fact]
    public void Wire_v3_keeps_the_target_change_discriminator_and_fields()
    {
        const string frame = """
            {"type":"targetChanged","roundId":1,"targetId":0,"targetTick":50,
             "state":{"x":40000000,"y":30000000,"vx":-5,"vy":6,"dx":1,"dy":-1}}
            """;
        var expected = RankedSamples.Changed() with { State = RankedSamples.State() with { X = 40_000_000, Y = 30_000_000 } };
        Assert.Equal(expected, RankedCodec.DecodeServer(Encoding.UTF8.GetBytes(frame)).Message);
        AssertFrame(frame, RankedCodec.Encode(expected));
    }

    private static void AssertFrame(string expected, byte[] encoded)
    {
        var actual = JsonElement.Parse(encoded);
        Assert.Equal("type", actual.EnumerateObject().First().Name);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), actual), actual.GetRawText());
    }

    [Fact]
    public void Ranked_messages_and_nested_dtos_keep_seeds_and_round_keys_off_the_wire()
    {
        var options = CodecOptions();
        Type[] roots = [typeof(RankedClientMessage), typeof(RankedServerMessage)];
        Type[] nested = [typeof(ChaosStateDto), typeof(TimingRulesDto), typeof(BestEntryDto), typeof(LeaderboardEntryDto)];
        var messages = roots.SelectMany(root => options.GetTypeInfo(root).PolymorphismOptions!.DerivedTypes);
        foreach (var type in messages.Select(m => m.DerivedType).Concat(nested))
        {
            foreach (var property in options.GetTypeInfo(type).Properties)
            {
                Assert.DoesNotContain("seed", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("roundKey", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Encoded_messages_are_camelCase_with_the_type_first() =>
        Assert.Equal("""{"type":"pong","pingId":3}""", Encoding.UTF8.GetString(RankedCodec.Encode(new PongMessage { PingId = 3 })));

    [Theory]
    [InlineData(""), InlineData("{"), InlineData("[]"), InlineData("""{"pingId":3}"""), InlineData("""{"type":"nope"}"""),
     InlineData("""{"type":"pong","pingId":3,"extra":1}"""), InlineData("""{"type":"pong"}"""), InlineData("""{"type":"pong","pingId":"3"}"""),
     InlineData("""{"type":"pong","pingId":3,"pingId":4}"""), InlineData("""{"type":"stopRound","roundId":1,"reason":null}"""),
     InlineData("""{"pingId":3,"type":"pong"}""")]
    public void Malformed_frames_are_refused_with_a_reason(string json)
    {
        var result = RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(json));
        Assert.False(result.Ok);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void A_frame_over_4096_bytes_is_refused_before_parsing()
    {
        var result = RankedCodec.DecodeClient(new byte[RankedProtocol.MaxFrameBytes + 1]);
        Assert.Equal("frame exceeds 4096 bytes", result.Error);
        Assert.Equal("frame exceeds 4096 bytes", RankedCodec.DecodeServer(new byte[RankedProtocol.MaxFrameBytes + 1]).Error);
    }

    [Fact]
    public void A_server_message_is_not_a_client_message() =>
        Assert.False(RankedCodec.DecodeClient(RankedCodec.Encode(RankedSamples.Ping())).Ok);

    [Fact]
    public void A_client_message_is_not_a_server_message() =>
        Assert.False(RankedCodec.DecodeServer(RankedCodec.Encode(RankedSamples.Pong())).Ok);

    [Fact]
    public void Decoding_applies_the_payload_limits()
    {
        var bytes = RankedCodec.Encode(RankedSamples.Shot() with { TargetTick = 7200 });
        Assert.Equal("TargetTick out of range", RankedCodec.DecodeClient(bytes).Error);
        var server = RankedCodec.Encode(RankedSamples.Ping() with { RttMs = -1 });
        Assert.Equal("RttMs out of range", RankedCodec.DecodeServer(server).Error);
    }

    [Fact]
    public void An_array_is_not_a_ping_id() =>
        Assert.False(RankedCodec.DecodeClient("""{"type":"pong","pingId":[1]}"""u8).Ok);

    [Fact]
    public void The_ranked_serializer_accepts_four_levels_and_rejects_five()
    {
        // No valid message reaches level five. JsonElement isolates the depth check from the DTO types.
        var json = JsonTypeInfo.CreateJsonTypeInfo<JsonElement>(CodecOptions());
        Assert.Equal(1, JsonSerializer.Deserialize("[[[[1]]]]", json)[0][0][0][0].GetInt32());
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("[[[[[1]]]]]", json));
    }

    private static JsonSerializerOptions CodecOptions()
    {
        var field = typeof(RankedCodec).GetField("Options", BindingFlags.Static | BindingFlags.NonPublic);
        return Assert.IsType<JsonSerializerOptions>(field?.GetValue(null));
    }
}

public sealed class RankedCodecHostileBytesTests
{
    private static byte[] Bytes(string prefix, byte[] middle, string suffix)
    {
        var head = Encoding.UTF8.GetBytes(prefix);
        var tail = Encoding.UTF8.GetBytes(suffix);
        var all = new byte[head.Length + middle.Length + tail.Length];
        head.CopyTo(all, 0);
        middle.CopyTo(all, head.Length);
        tail.CopyTo(all, head.Length + middle.Length);
        return all;
    }

    private static void AssertRefused(byte[] frame)
    {
        var client = RankedCodec.DecodeClient(frame);
        var server = RankedCodec.DecodeServer(frame);
        Assert.False(client.Ok);
        Assert.False(server.Ok);
    }

    [Fact]
    public void Invalid_utf8_inside_a_string_value_is_refused()
    {
        AssertRefused(Bytes("{\"type\":\"hello\",\"protocolVersion\":1,\"buildId\":\"a", new byte[] { 0xFF }, "b\",\"protectionStatus\":\"none\",\"steamId\":1,\"ticket\":\"ab\"}"));
        AssertRefused(Bytes("{\"type\":\"error\",\"code\":\"busy\",\"message\":\"a", new byte[] { 0xC3, 0x28 }, "\"}"));
    }

    [Fact]
    public void Invalid_utf8_inside_the_type_discriminator_is_refused()
    {
        AssertRefused(Bytes("""{"type":"po""", new byte[] { 0xFF, 0xFE }, """ng","pingId":3}"""));
    }

    [Fact]
    public void Random_bytes_never_throw_and_are_refused()
    {
        var random = new Random(1);
        for (var i = 0; i < 500; i++)
        {
            var frame = new byte[random.Next(1, 201)];
            random.NextBytes(frame);
            AssertRefused(frame);
        }
    }

    [Fact]
    public void Bound_has_only_its_discriminator() =>
        Assert.Equal("""{"type":"bound"}""", Encoding.UTF8.GetString(RankedCodec.Encode(new BoundMessage())));

    [Fact]
    public void Every_server_round_message_fits_in_one_channel_message()
    {
        var max = new ChaosStateDto { X = PayloadLimits.MaxXExclusive * 256L - 1, Y = PayloadLimits.MaxYExclusive * 256L - 1, Vx = -RankedProtocol.MaxSpeedQ8, Vy = -RankedProtocol.MaxSpeedQ8, Dx = -RankedProtocol.MaxSpeedQ8, Dy = -RankedProtocol.MaxSpeedQ8 };
        RankedServerMessage[] messages =
        {
            new RoundStartingMessage { RoundId = long.MaxValue, CountdownMs = 10000, RulesHash = RankedSamples.Hash64 },
            new TargetSpawnedMessage { RoundId = long.MaxValue, TargetId = int.MaxValue, RoundTick = 7199, StartTick = 240, State = max },
            new TargetChangedMessage { RoundId = long.MaxValue, TargetId = int.MaxValue, TargetTick = 7199, State = max },
            new ShotDecidedMessage { RoundId = long.MaxValue, Sequence = int.MaxValue, Status = RankedShotStatuses.Rejected, Reason = new string('<', PayloadLimits.MaxStringLength), TargetId = int.MaxValue, Hits = int.MaxValue, Misses = int.MaxValue },
            new RoundEndedMessage { RoundId = long.MaxValue, Terminal = RankedTerminals.Aborted, AbortReason = new string('<', PayloadLimits.MaxStringLength), Score = int.MaxValue, Hits = int.MaxValue, Misses = int.MaxValue, Expired = int.MaxValue, Rejected = int.MaxValue, AccuracyBasisPoints = 10000, MedianAcquisitionTicks = int.MaxValue, MeanAcquisitionTicksX1000 = long.MaxValue, NewBest = true, Rank = int.MaxValue },
            new PingMessage { PingId = long.MaxValue, RttMs = 60000 },
            new BoundMessage(),
            new ServerErrorMessage { Code = RankedErrorCodes.ProtocolViolation, Message = new string('<', ChannelLimits.MaxChannelErrorMessageLength) },
        };
        foreach (var m in messages)
        {
            Assert.Null(RankedPayloadLimits.Validate(m));
            Assert.InRange(RankedCodec.Encode(m).Length, 1, ChannelLimits.MaxMessageBytes);
        }
    }

    [Fact]
    public void A_full_length_error_message_of_escaped_characters_would_not_fit_in_one_channel_message()
    {
        var m = new ServerErrorMessage { Code = RankedErrorCodes.ProtocolViolation, Message = new string('<', PayloadLimits.MaxMessageLength) };
        Assert.Null(RankedPayloadLimits.Validate(m));
        Assert.True(RankedCodec.Encode(m).Length > ChannelLimits.MaxMessageBytes);
    }

    [Fact]
    public void Every_client_round_message_fits_in_one_channel_message()
    {
        RankedClientMessage[] messages =
        {
            new StartRoundMessage(),
            new ShotMessage { RoundId = long.MaxValue, Sequence = int.MaxValue, TargetId = int.MaxValue, TargetTick = 7199, X = PayloadLimits.MaxXExclusive - 1, Y = PayloadLimits.MaxYExclusive - 1 },
            new StopRoundMessage { RoundId = long.MaxValue, Reason = RankedStopReasons.DisplayChange },
            new PongMessage { PingId = long.MaxValue },
            new BindMessage { Token = new string('f', RankedProtocol.ChannelTokenHexLength) },
        };
        foreach (var m in messages)
        {
            Assert.Null(RankedPayloadLimits.Validate(m));
            Assert.InRange(RankedCodec.Encode(m).Length, 1, ChannelLimits.MaxMessageBytes);
        }
    }
}
