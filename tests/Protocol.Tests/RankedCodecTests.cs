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
