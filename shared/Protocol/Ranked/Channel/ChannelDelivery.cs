using System;
using System.Collections.Generic;

namespace PrecisionArena.Protocol;

/// <summary>A message handed up to the owner, with the arrival time of the datagram that first carried it.</summary>
public sealed record ChannelDelivered(byte[] Payload, long ArrivalUs);

/// <summary>What <see cref="ChannelDelivery.Receive"/> made of a datagram.</summary>
public readonly record struct ChannelReceipt(IReadOnlyList<ChannelDelivered> Delivered, bool AcknowledgementAdvanced, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
/// Repeat-until-acknowledged delivery over an unreliable datagram link, with no I/O and no clock of its own: the owner
/// passes times in microseconds on one monotonic clock, calls <see cref="Poll"/> when <see cref="NextPollUs"/> is due and
/// sends what it returns. Every datagram carries the receive count and the oldest unacknowledged messages that fit.
/// Not thread-safe: the owner locks.
/// </summary>
public sealed class ChannelDelivery
{
    private const int FrameOverhead = 6;
    private const int MessageOverhead = 6;

    private readonly List<ChannelMessage> _unacknowledged = [];
    private readonly SortedDictionary<uint, (byte[] Payload, long ArrivalUs)> _held = [];
    private uint _carriedUpTo;
    private bool _acknowledgementOwed;
    private bool _acknowledgementUrgent;
    private long _lastSendUs;

    /// <summary>Messages enqueued so far; the next sequence number.</summary>
    public uint Sent { get; private set; }

    /// <summary>One past the last sequence included in a datagram by <see cref="Poll"/>.</summary>
    public uint Carried => _carriedUpTo;

    /// <summary>How many of our messages the peer has received in order.</summary>
    public uint AcknowledgedByPeer { get; private set; }

    /// <summary>How many of the peer's messages have been delivered in order.</summary>
    public uint Received { get; private set; }

    public int Unacknowledged => _unacknowledged.Count;

    /// <summary>True once an enqueue was refused because 64 messages were already unacknowledged.</summary>
    public bool Overflowed { get; private set; }

    /// <summary>
    /// <see cref="long.MinValue"/> when <see cref="Poll"/> would send now, the next resend time when only a resend is
    /// pending, and <see cref="long.MaxValue"/> when nothing is unacknowledged.
    /// </summary>
    public long NextPollUs
    {
        get
        {
            if (_acknowledgementUrgent || HasUncarried())
                return long.MinValue;
            // A duplicate-only acknowledgement waits a resend interval, so two busy ends cannot bounce datagrams.
            return _unacknowledged.Count > 0 || _acknowledgementOwed ? _lastSendUs + ChannelLimits.ResendIntervalUs : long.MaxValue;
        }
    }

    public bool TryEnqueue(byte[] payload, out uint sequence)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length is < 1 or > ChannelLimits.MaxMessageBytes)
            throw new ArgumentException("payload must be 1 to 1100 bytes", nameof(payload));
        if (_unacknowledged.Count >= ChannelLimits.MaxUnacknowledged)
        {
            Overflowed = true;
            sequence = 0;
            return false;
        }
        sequence = Sent++;
        _unacknowledged.Add(new ChannelMessage(sequence, payload));
        return true;
    }

    public ChannelReceipt Receive(ReadOnlySpan<byte> datagram, long arrivalUs)
    {
        var frame = ChannelFrame.Decode(datagram);
        if (!frame.Ok)
            return Refuse(frame.Error);

        var advanced = false;
        if (frame.Acknowledged > Sent)
            return Refuse("acknowledges unsent messages");
        if (frame.Acknowledged > AcknowledgedByPeer)
        {
            var drop = (int)(frame.Acknowledged - AcknowledgedByPeer);
            _unacknowledged.RemoveRange(0, drop);
            AcknowledgedByPeer = frame.Acknowledged;
            advanced = true;
        }

        foreach (var message in frame.Messages)
        {
            if (message.Sequence < Received || _held.ContainsKey(message.Sequence))
                _acknowledgementOwed = true;
            else if (message.Sequence - Received >= ChannelLimits.MaxHeldOutOfOrder)
                return new ChannelReceipt([], advanced, "sequence too far ahead");
            else
            {
                _held.Add(message.Sequence, (message.Payload, arrivalUs));
                _acknowledgementOwed = true;
                _acknowledgementUrgent = true;
            }
        }

        var delivered = new List<ChannelDelivered>();
        while (_held.Remove(Received, out var next))
        {
            delivered.Add(new ChannelDelivered(next.Payload, next.ArrivalUs));
            Received++;
        }
        return new ChannelReceipt(delivered, advanced, null);
    }

    public byte[]? Poll(long nowUs)
    {
        if (nowUs < NextPollUs)
            return null;
        var batch = NextBatch();

        var datagram = ChannelFrame.Encode(Received, batch);
        if (batch.Count > 0 && batch[^1].Sequence + 1 > _carriedUpTo)
            _carriedUpTo = batch[^1].Sequence + 1;
        _acknowledgementOwed = false;
        _acknowledgementUrgent = false;
        _lastSendUs = nowUs;
        return datagram;
    }

    private bool HasUncarried()
    {
        var batch = NextBatch();
        return batch.Count > 0 && batch[^1].Sequence >= _carriedUpTo;
    }

    private List<ChannelMessage> NextBatch()
    {
        var batch = new List<ChannelMessage>();
        var size = FrameOverhead;
        foreach (var message in _unacknowledged)
        {
            size += MessageOverhead + message.Payload.Length;
            if (size > ChannelLimits.MaxDatagramBytes)
                break;
            batch.Add(message);
        }
        return batch;
    }

    private static ChannelReceipt Refuse(string? error) => new([], false, error);
}
