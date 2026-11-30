using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace PrecisionArena.Protocol;

/// <summary>
/// Puts DTLS handshake datagrams back in record order before the DTLS library reads them. BouncyCastle sends one record
/// per datagram and drops a record from the next epoch that arrives early (a Finished ahead of its ChangeCipherSpec), so
/// a reordered flight would otherwise wait for a resend.
/// </summary>
/// <remarks>
/// Each datagram is ordered by its first record's epoch and 48-bit sequence. The immediate successor of the record
/// delivered last goes at once: the same epoch with the next sequence, or the next epoch's sequence 0 straight after a
/// ChangeCipherSpec. So does anything at or below the last delivered record (a late copy or a duplicate), and anything
/// that isn't a DTLS 1.x record. Anything else is held until its predecessor arrives, for at most the hold time, after
/// which the gap counts as lost. Not thread-safe. Times are microseconds on any one monotonic clock.
/// </remarks>
public sealed class HandshakeReorderBuffer
{
    private const int RecordHeaderBytes = 13;
    private const byte DtlsMajorVersion = 0xFE;
    private const byte ChangeCipherSpec = 20;

    private readonly long _holdUs;
    private readonly int _capacity;
    private readonly SortedList<ulong, Entry> _held = [];
    private readonly Queue<Entry> _ready = new();
    private bool _started;
    private ulong _lastKey;
    private bool _lastWasChangeCipherSpec;

    public HandshakeReorderBuffer(int holdMs = ChannelLimits.HandshakeReorderHoldMs, int capacity = 16)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(holdMs);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _holdUs = holdMs * 1000L;
        _capacity = capacity;
    }

    /// <summary>Datagrams added and not yet taken, held or ready.</summary>
    public int Count => _held.Count + _ready.Count;

    /// <summary>The earliest time a held datagram must be released, or <see cref="long.MaxValue"/> when none is held.</summary>
    public long NextDueUs
    {
        get
        {
            var due = long.MaxValue;
            foreach (var entry in _held.Values)
            {
                due = Math.Min(due, entry.DueUs);
            }

            return due;
        }
    }

    /// <summary>Marks a datagram the DTLS library has already read as the last delivered, so what follows it isn't held.</summary>
    public void Seed(ReadOnlySpan<byte> datagram)
    {
        if (TryReadKey(datagram, out var key, out var type))
        {
            MarkDelivered(key, type);
        }
    }

    public void Add(byte[] datagram, long nowUs)
    {
        ArgumentNullException.ThrowIfNull(datagram);
        if (!TryReadKey(datagram, out var key, out var type) || (_started && key <= _lastKey))
        {
            // Not a record we can order, or a late copy or duplicate: the DTLS library sorts those out itself.
            _ready.Enqueue(new Entry(datagram, type, nowUs, nowUs));
            return;
        }

        var entry = new Entry(datagram, type, nowUs, nowUs + _holdUs);
        if (!_started || IsSuccessor(key))
        {
            Deliver(key, entry);
            DeliverRuns();
            return;
        }

        // A second copy of a held datagram adds nothing.
        if (_held.TryAdd(key, entry) && _held.Count > _capacity)
        {
            ReleaseLowest();
        }
    }

    public bool TryTake(long nowUs, [NotNullWhen(true)] out byte[]? datagram) => TryTake(nowUs, out datagram, out _);

    /// <summary>The next datagram due by <paramref name="nowUs"/>, with the time it was added.</summary>
    public bool TryTake(long nowUs, [NotNullWhen(true)] out byte[]? datagram, out long addedUs)
    {
        while (_held.Count > 0 && NextDueUs <= nowUs)
        {
            ReleaseLowest();
        }

        if (_ready.TryDequeue(out var entry))
        {
            datagram = entry.Datagram;
            addedUs = entry.AddedUs;
            return true;
        }

        datagram = null;
        addedUs = 0;
        return false;
    }

    /// <summary>Treats the gap below the lowest held datagram as lost: releases it and whatever runs on from it.</summary>
    private void ReleaseLowest()
    {
        var key = _held.Keys[0];
        var entry = _held.Values[0];
        _held.RemoveAt(0);
        Deliver(key, entry);
        DeliverRuns();
    }

    /// <summary>Releases the held datagrams that now follow the last delivered one, and any it has overtaken.</summary>
    private void DeliverRuns()
    {
        while (_held.Count > 0)
        {
            var key = _held.Keys[0];
            if (key > _lastKey && !IsSuccessor(key))
            {
                return;
            }

            var entry = _held.Values[0];
            _held.RemoveAt(0);
            if (key > _lastKey)
            {
                Deliver(key, entry);
            }
            else
            {
                // Overtaken when the epoch moved on past it: a late copy now.
                _ready.Enqueue(entry);
            }
        }
    }

    private void Deliver(ulong key, Entry entry)
    {
        _ready.Enqueue(entry);
        MarkDelivered(key, entry.Type);
    }

    private void MarkDelivered(ulong key, byte type)
    {
        _started = true;
        _lastKey = key;
        _lastWasChangeCipherSpec = type == ChangeCipherSpec;
    }

    private bool IsSuccessor(ulong key) =>
        key == _lastKey + 1 || (_lastWasChangeCipherSpec && key == ((_lastKey >> 48) + 1) << 48);

    /// <summary>The first record's epoch (high 16 bits) and sequence (low 48 bits), and its content type.</summary>
    private static bool TryReadKey(ReadOnlySpan<byte> datagram, out ulong key, out byte type)
    {
        key = 0;
        type = 0;
        if (datagram.Length < RecordHeaderBytes || datagram[1] != DtlsMajorVersion)
        {
            return false;
        }

        type = datagram[0];
        ulong epoch = BinaryPrimitives.ReadUInt16BigEndian(datagram[3..]);
        var sequence = ((ulong)BinaryPrimitives.ReadUInt16BigEndian(datagram[5..]) << 32) | BinaryPrimitives.ReadUInt32BigEndian(datagram[7..]);
        key = (epoch << 48) | sequence;
        return true;
    }

    private readonly record struct Entry(byte[] Datagram, byte Type, long AddedUs, long DueUs);
}
