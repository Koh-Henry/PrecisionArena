using System;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class ChannelFrameTests
{
    private static byte[] Valid() =>
        ChannelFrame.Encode(7, [new ChannelMessage(3, [1, 2, 3]), new ChannelMessage(4, [9])]);

    [Fact]
    public void A_frame_round_trips()
    {
        var result = ChannelFrame.Decode(Valid());
        Assert.True(result.Ok);
        Assert.Equal(7u, result.Acknowledged);
        Assert.Equal(2, result.Messages.Count);
        Assert.Equal(3u, result.Messages[0].Sequence);
        Assert.Equal(new byte[] { 1, 2, 3 }, result.Messages[0].Payload);
        Assert.Equal(4u, result.Messages[1].Sequence);
        Assert.Equal(new byte[] { 9 }, result.Messages[1].Payload);
    }

    [Fact]
    public void The_layout_is_version_acknowledged_count_then_sequence_length_payload()
    {
        Assert.Equal(new byte[] { 1, 0, 0, 0, 7, 1, 0, 0, 0, 5, 0, 2, 0xAA, 0xBB },
            ChannelFrame.Encode(7, [new ChannelMessage(5, [0xAA, 0xBB])]));
    }

    public static TheoryData<string, byte[]> Malformed()
    {
        var valid = Valid();
        var wrongVersion = (byte[])valid.Clone();
        wrongVersion[0] = 2;
        var trailing = new byte[valid.Length + 1];
        valid.CopyTo(trailing, 0);
        var zeroLength = new byte[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        var repeated = new byte[] { 1, 0, 0, 0, 0, 2, 0, 0, 0, 4, 0, 1, 1, 0, 0, 0, 4, 0, 1, 1 };
        var decreasing = new byte[] { 1, 0, 0, 0, 0, 2, 0, 0, 0, 4, 0, 1, 1, 0, 0, 0, 3, 0, 1, 1 };
        return new TheoryData<string, byte[]>
        {
            { "empty", [] },
            { "version", wrongVersion },
            { "truncated header", valid[..4] },
            { "truncated message header", valid[..9] },
            { "truncated payload", valid[..^1] },
            { "trailing bytes", trailing },
            { "zero length", zeroLength },
            { "repeated sequence", repeated },
            { "decreasing sequence", decreasing },
        };
    }

    [Theory, MemberData(nameof(Malformed))]
    public void Malformed_frames_are_refused(string why, byte[] datagram)
    {
        var result = ChannelFrame.Decode(datagram);
        Assert.False(result.Ok, why);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    [Fact]
    public void Decode_limits_the_complete_datagram_even_when_both_messages_fit()
    {
        static byte[] Frame(byte secondLength) =>
        [
            1, 0, 0, 0, 0, 2,
            0, 0, 0, 0, 0x04, 0x4C, .. new byte[1100],
            0, 0, 0, 1, 0, secondLength, .. new byte[secondLength],
        ];

        var full = Frame(82);
        Assert.Equal(1200, full.Length);
        Assert.Equal(full, ChannelFrame.Encode(0, [new(0, new byte[1100]), new(1, new byte[82])]));
        var decoded = ChannelFrame.Decode(full);
        Assert.True(decoded.Ok);
        Assert.Collection(decoded.Messages,
            first => Assert.Equal(1100, first.Payload.Length),
            second => Assert.Equal(82, second.Payload.Length));

        var over = Frame(83);
        Assert.Equal(1201, over.Length);
        Assert.Equal("datagram exceeds 1200 bytes", ChannelFrame.Decode(over).Error);
    }

    [Fact]
    public void Decode_limits_a_complete_message_even_when_the_datagram_fits()
    {
        static byte[] Frame(int length) =>
            [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, (byte)(length >> 8), (byte)length, .. new byte[length]];

        var decoded = ChannelFrame.Decode(Frame(1100));
        Assert.True(decoded.Ok);
        Assert.Equal(1100, Assert.Single(decoded.Messages).Payload.Length);
        Assert.Equal("message length out of range", ChannelFrame.Decode(Frame(1101)).Error);
    }

    [Fact]
    public void Encoding_1201_bytes_throws_even_when_both_messages_fit()
    {
        var error = Assert.Throws<ArgumentException>("messages", () =>
            ChannelFrame.Encode(0, [new(0, new byte[1100]), new(1, new byte[83])]));
        Assert.StartsWith("datagram exceeds 1200 bytes", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0), InlineData(1101)]
    public void Encoding_a_payload_outside_1_to_1100_bytes_throws(int length)
    {
        var error = Assert.Throws<ArgumentException>("messages", () => ChannelFrame.Encode(0, [new(0, new byte[length])]));
        Assert.StartsWith("payload must be 1 to 1100 bytes", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_frame_with_no_messages_round_trips()
    {
        var result = ChannelFrame.Decode(ChannelFrame.Encode(12, []));
        Assert.True(result.Ok);
        Assert.Equal(12u, result.Acknowledged);
        Assert.Empty(result.Messages);
    }
}
