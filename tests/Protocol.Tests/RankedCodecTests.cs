using System;
using System.Text;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class RankedCodecTests
{
    [Theory, MemberData(nameof(RankedSamples.ClientMessages), MemberType = typeof(RankedSamples))]
    public void Every_client_message_round_trips(RankedClientMessage m) =>
        Assert.Equal(m, RankedCodec.DecodeClient(RankedCodec.Encode(m)).Message);

    [Theory, MemberData(nameof(RankedSamples.ServerMessages), MemberType = typeof(RankedSamples))]
    public void Every_server_message_round_trips(RankedServerMessage m) =>
        Assert.Equal(m, RankedCodec.DecodeServer(RankedCodec.Encode(m)).Message);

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
    public void Nesting_deeper_than_the_limit_is_refused() =>
        Assert.False(RankedCodec.DecodeClient(Encoding.UTF8.GetBytes("""{"type":"pong","pingId":[[[[[1]]]]]}""")).Ok);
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
    public void Channel_messages_round_trip()
    {
        Assert.Equal(RankedSamples.Offer(), RankedCodec.DecodeServer(RankedCodec.Encode(RankedSamples.Offer())).Message);
        Assert.Equal(new BoundMessage(), RankedCodec.DecodeServer(RankedCodec.Encode(new BoundMessage())).Message);
        Assert.Equal(RankedSamples.Bind(), RankedCodec.DecodeClient(RankedCodec.Encode(RankedSamples.Bind())).Message);
        Assert.Equal("""{"type":"bound"}""", Encoding.UTF8.GetString(RankedCodec.Encode(new BoundMessage())));
    }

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
