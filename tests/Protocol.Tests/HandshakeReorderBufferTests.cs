using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class HandshakeReorderBufferTests
{
    private const byte ChangeCipherSpec = 20;
    private const byte Handshake = 22;
    private const long HoldUs = ChannelLimits.HandshakeReorderHoldMs * 1000L;

    /// <summary>A datagram whose first record header is DTLS 1.2 with this type, epoch and sequence.</summary>
    private static byte[] Record(int epoch, long sequence, byte type = Handshake)
    {
        var datagram = new byte[13 + 4];
        datagram[0] = type;
        datagram[1] = 0xFE;
        datagram[2] = 0xFD;
        datagram[3] = (byte)(epoch >> 8);
        datagram[4] = (byte)epoch;
        for (var i = 0; i < 6; i++)
        {
            datagram[5 + i] = (byte)(sequence >> (8 * (5 - i)));
        }

        datagram[12] = 4;
        return datagram;
    }

    private static List<byte[]> TakeAll(HandshakeReorderBuffer buffer, long nowUs)
    {
        var taken = new List<byte[]>();
        while (buffer.TryTake(nowUs, out var datagram, out _))
        {
            taken.Add(datagram);
        }

        return taken;
    }

    /// <summary>A buffer that has delivered one record already, so the next one is judged against it.</summary>
    private static HandshakeReorderBuffer After(byte[] delivered, int capacity = 16)
    {
        var buffer = new HandshakeReorderBuffer(capacity: capacity);
        buffer.Add(delivered, 0);
        Assert.Same(delivered, Assert.Single(TakeAll(buffer, 0)));
        return buffer;
    }

    [Fact]
    public void Datagrams_in_order_are_delivered_at_once()
    {
        var buffer = new HandshakeReorderBuffer();

        for (var sequence = 0; sequence < 4; sequence++)
        {
            var datagram = Record(0, sequence);
            buffer.Add(datagram, sequence * 10);
            Assert.Same(datagram, Assert.Single(TakeAll(buffer, sequence * 10)));
        }

        Assert.Equal(0, buffer.Count);
        Assert.Equal(long.MaxValue, buffer.NextDueUs);
    }

    [Fact]
    public void A_swapped_pair_is_delivered_in_order_without_waiting()
    {
        var buffer = After(Record(0, 0));
        var first = Record(0, 1);
        var second = Record(0, 2);

        buffer.Add(second, 100);
        Assert.Empty(TakeAll(buffer, 100));
        Assert.Equal(1, buffer.Count);
        buffer.Add(first, 200);

        Assert.True(buffer.TryTake(200, out var firstTaken, out var firstAddedUs));
        Assert.Same(first, firstTaken);
        Assert.Equal(200, firstAddedUs);
        Assert.True(buffer.TryTake(200, out var secondTaken, out var secondAddedUs));
        Assert.Same(second, secondTaken);
        Assert.Equal(100, secondAddedUs);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void A_finished_ahead_of_its_change_cipher_spec_waits_for_it()
    {
        var buffer = After(Record(0, 4));
        var changeCipherSpec = Record(0, 5, ChangeCipherSpec);
        var finished = Record(1, 0);

        buffer.Add(finished, 1_000);
        Assert.Empty(TakeAll(buffer, 1_000));
        Assert.Equal(1_000 + HoldUs, buffer.NextDueUs);
        buffer.Add(changeCipherSpec, 6_000);

        Assert.Equal([changeCipherSpec, finished], TakeAll(buffer, 6_000));
        Assert.Equal(long.MaxValue, buffer.NextDueUs);
    }

    [Fact]
    public void The_next_epoch_s_first_record_follows_a_change_cipher_spec_at_once()
    {
        var buffer = After(Record(0, 5, ChangeCipherSpec));
        var finished = Record(1, 0);

        buffer.Add(finished, 10);

        Assert.Same(finished, Assert.Single(TakeAll(buffer, 10)));
    }

    [Fact]
    public void The_next_epoch_s_first_record_is_held_after_any_other_record()
    {
        var buffer = After(Record(0, 5, Handshake));

        buffer.Add(Record(1, 0), 10);

        Assert.Empty(TakeAll(buffer, 10));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void A_gap_that_never_fills_is_released_after_the_hold_up_to_the_next_gap()
    {
        var buffer = After(Record(0, 0));
        var two = Record(0, 2);
        var three = Record(0, 3);
        var five = Record(0, 5);
        buffer.Add(two, 1_000);
        buffer.Add(three, 2_000);
        buffer.Add(five, 3_000);

        Assert.Empty(TakeAll(buffer, 1_000 + HoldUs - 1));
        Assert.Equal(1_000 + HoldUs, buffer.NextDueUs);
        Assert.Equal([two, three], TakeAll(buffer, 1_000 + HoldUs));

        Assert.Equal(3_000 + HoldUs, buffer.NextDueUs);
        Assert.Empty(TakeAll(buffer, 3_000 + HoldUs - 1));
        Assert.Equal([five], TakeAll(buffer, 3_000 + HoldUs));
    }

    [Fact]
    public void Late_copies_and_duplicates_are_delivered_at_once()
    {
        var buffer = After(Record(0, 0));
        buffer.Add(Record(0, 1), 10);
        buffer.Add(Record(0, 2), 20);
        Assert.Equal(2, TakeAll(buffer, 20).Count);
        buffer.Add(Record(0, 4), 30);

        var late = Record(0, 1);
        var duplicate = Record(0, 2);
        buffer.Add(late, 40);
        buffer.Add(duplicate, 50);

        Assert.Equal([late, duplicate], TakeAll(buffer, 50));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void A_copy_of_a_held_datagram_is_kept_once()
    {
        var buffer = After(Record(0, 0));
        var held = Record(0, 2);
        buffer.Add(held, 10);
        buffer.Add(Record(0, 2), 20);
        Assert.Equal(1, buffer.Count);

        var one = Record(0, 1);
        buffer.Add(one, 30);

        Assert.Equal([one, held], TakeAll(buffer, 30));
    }

    [Fact]
    public void Junk_and_short_datagrams_are_delivered_at_once_and_leave_the_order_alone()
    {
        var buffer = After(Record(0, 0));
        var held = Record(0, 2);
        buffer.Add(held, 10);

        var shortDatagram = new byte[12];
        var notDtls = Record(0, 1);
        notDtls[1] = 0x03;
        buffer.Add(shortDatagram, 20);
        buffer.Add(notDtls, 30);
        Assert.Equal([shortDatagram, notDtls], TakeAll(buffer, 30));

        var one = Record(0, 1);
        buffer.Add(one, 40);
        Assert.Equal([one, held], TakeAll(buffer, 40));
    }

    [Fact]
    public void The_first_datagram_is_delivered_at_once_unless_the_buffer_was_seeded()
    {
        var unseeded = new HandshakeReorderBuffer();
        var first = Record(0, 7);
        unseeded.Add(first, 0);
        Assert.Same(first, Assert.Single(TakeAll(unseeded, 0)));

        var seeded = new HandshakeReorderBuffer();
        seeded.Seed(Record(0, 1));
        var three = Record(0, 3);
        var two = Record(0, 2);
        seeded.Add(three, 0);
        Assert.Empty(TakeAll(seeded, 0));
        seeded.Add(two, 10);
        Assert.Equal([two, three], TakeAll(seeded, 10));
    }

    [Fact]
    public void A_seed_that_is_not_a_record_leaves_the_buffer_unseeded()
    {
        var buffer = new HandshakeReorderBuffer();
        buffer.Seed(new byte[5]);
        var first = Record(0, 7);

        buffer.Add(first, 0);

        Assert.Same(first, Assert.Single(TakeAll(buffer, 0)));
    }

    [Fact]
    public void Past_capacity_the_lowest_key_is_released_with_what_follows_it()
    {
        var buffer = After(Record(0, 0), capacity: 3);
        var three = Record(0, 3);
        var four = Record(0, 4);
        var five = Record(0, 5);
        buffer.Add(five, 10);
        buffer.Add(three, 20);
        buffer.Add(four, 30);
        Assert.Empty(TakeAll(buffer, 30));

        buffer.Add(Record(0, 7), 40);

        Assert.Equal([three, four, five], TakeAll(buffer, 40));
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Taking_reports_when_the_datagram_was_added()
    {
        var buffer = new HandshakeReorderBuffer();
        buffer.Add(Record(0, 0), 1_234);

        Assert.True(buffer.TryTake(5_000, out var datagram, out var addedUs));
        Assert.NotNull(datagram);
        Assert.Equal(1_234, addedUs);
        Assert.False(buffer.TryTake(5_000, out _, out _));
    }

    [Fact]
    public void Records_order_by_epoch_before_sequence()
    {
        var buffer = After(Record(0, 5, ChangeCipherSpec));
        var laterEpoch = Record(1, 1);
        var earlierEpoch = Record(0, 9);
        buffer.Add(laterEpoch, 10);
        buffer.Add(earlierEpoch, 20);

        Assert.Equal([earlierEpoch, laterEpoch], TakeAll(buffer, 20 + HoldUs));
    }

    [Theory]
    [InlineData(-1, 16)]
    [InlineData(30, 0)]
    public void Construction_refuses_a_negative_hold_or_no_capacity(int holdMs, int capacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HandshakeReorderBuffer(holdMs, capacity));
    }
}
