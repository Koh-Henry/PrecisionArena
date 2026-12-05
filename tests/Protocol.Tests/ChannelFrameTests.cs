using System;
using System.Collections.Generic;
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
        var tooLong = new byte[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0x04, 0x4D };
        var repeated = new byte[] { 1, 0, 0, 0, 0, 2, 0, 0, 0, 4, 0, 1, 1, 0, 0, 0, 4, 0, 1, 1 };
        var decreasing = new byte[] { 1, 0, 0, 0, 0, 2, 0, 0, 0, 4, 0, 1, 1, 0, 0, 0, 3, 0, 1, 1 };
        return new TheoryData<string, byte[]>
        {
            { "empty", [] },
            { "oversize", new byte[ChannelLimits.MaxDatagramBytes + 1] },
            { "version", wrongVersion },
            { "truncated header", valid[..4] },
            { "truncated message header", valid[..9] },
            { "truncated payload", valid[..^1] },
            { "trailing bytes", trailing },
            { "zero length", zeroLength },
            { "length over 1100", tooLong },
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
    public void Encoding_more_than_1200_bytes_throws()
    {
        var messages = new List<ChannelMessage> { new(0, new byte[1100]), new(1, new byte[1100]) };
        Assert.Throws<ArgumentException>(() => ChannelFrame.Encode(0, messages));
    }

    [Theory]
    [InlineData(0), InlineData(1101)]
    public void Encoding_a_payload_outside_1_to_1100_bytes_throws(int length) =>
        Assert.Throws<ArgumentException>(() => ChannelFrame.Encode(0, [new ChannelMessage(0, new byte[length])]));

    [Fact]
    public void A_frame_with_no_messages_round_trips()
    {
        var result = ChannelFrame.Decode(ChannelFrame.Encode(12, []));
        Assert.True(result.Ok);
        Assert.Equal(12u, result.Acknowledged);
        Assert.Empty(result.Messages);
    }
}
