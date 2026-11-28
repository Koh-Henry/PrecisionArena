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
}
