using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace PrecisionArena.Protocol;

public sealed record ChannelMessage(uint Sequence, byte[] Payload);

public readonly record struct ChannelFrameDecodeResult(uint Acknowledged, IReadOnlyList<ChannelMessage> Messages, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Plaintext datagrams start with a version byte, a big-endian u32 acknowledgement and a message count byte.
/// Each message contains a big-endian u32 sequence, a big-endian u16 length and the payload.
/// </summary>
public static class ChannelFrame
{
    private const int HeaderBytes = 6;
    private const int MessageHeaderBytes = 6;
    private static readonly string DatagramTooLarge = $"datagram exceeds {ChannelLimits.MaxDatagramBytes} bytes";

    internal static void ValidatePayloadLength(int payloadLength, string paramName)
    {
        if (payloadLength is < 1 or > ChannelLimits.MaxMessageBytes)
            throw new ArgumentException($"payload must be 1 to {ChannelLimits.MaxMessageBytes} bytes", paramName);
    }

    internal static int FittingCount(IReadOnlyList<ChannelMessage> messages)
    {
        var total = HeaderBytes;
        for (var i = 0; i < messages.Count; i++)
        {
            total += MessageHeaderBytes + messages[i].Payload.Length;
            if (total > ChannelLimits.MaxDatagramBytes)
                return i;
        }
        return messages.Count;
    }

    public static byte[] Encode(uint acknowledged, IReadOnlyList<ChannelMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count > byte.MaxValue)
            throw new ArgumentException("too many messages for one datagram", nameof(messages));
        var total = HeaderBytes;
        foreach (var message in messages)
        {
            ValidatePayloadLength(message.Payload.Length, nameof(messages));
            total += MessageHeaderBytes + message.Payload.Length;
        }
        if (total > ChannelLimits.MaxDatagramBytes)
            throw new ArgumentException(DatagramTooLarge, nameof(messages));

        var buffer = new byte[total];
        buffer[0] = ChannelLimits.FrameVersion;
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(1), acknowledged);
        buffer[5] = (byte)messages.Count;
        var offset = HeaderBytes;
        foreach (var message in messages)
        {
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), message.Sequence);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 4), (ushort)message.Payload.Length);
            message.Payload.CopyTo(buffer, offset + MessageHeaderBytes);
            offset += MessageHeaderBytes + message.Payload.Length;
        }
        return buffer;
    }

    public static ChannelFrameDecodeResult Decode(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length > ChannelLimits.MaxDatagramBytes)
            return Fail(DatagramTooLarge);
        if (datagram.Length < HeaderBytes)
            return Fail("truncated header");
        if (datagram[0] != ChannelLimits.FrameVersion)
            return Fail("unsupported frame version");

        var acknowledged = BinaryPrimitives.ReadUInt32BigEndian(datagram[1..]);
        int count = datagram[5];
        var messages = new List<ChannelMessage>(count);
        var offset = HeaderBytes;
        for (var i = 0; i < count; i++)
        {
            if (datagram.Length - offset < MessageHeaderBytes)
                return Fail("truncated message header");
            var sequence = BinaryPrimitives.ReadUInt32BigEndian(datagram[offset..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(datagram[(offset + 4)..]);
            offset += MessageHeaderBytes;
            if (length is < 1 or > ChannelLimits.MaxMessageBytes)
                return Fail("message length out of range");
            if (datagram.Length - offset < length)
                return Fail("truncated message");
            if (messages.Count > 0 && sequence <= messages[^1].Sequence)
                return Fail("sequences do not increase");
            messages.Add(new ChannelMessage(sequence, datagram.Slice(offset, length).ToArray()));
            offset += length;
        }
        if (offset != datagram.Length)
            return Fail("trailing bytes");
        return new ChannelFrameDecodeResult(acknowledged, messages, null);
    }

    private static ChannelFrameDecodeResult Fail(string error) => new(0, [], error);
}
