using System;
using System.Linq;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class ChannelDeliveryTests
{
    private static byte[] Frame(uint ack, params (uint Seq, byte Fill)[] messages) =>
        ChannelFrame.Encode(ack, messages.Select(m => new ChannelMessage(m.Seq, [m.Fill])).ToList());

    private static byte[] Msg(int i) => [(byte)i, (byte)(i >> 8), 1];

    [Fact]
    public void Messages_arrive_once_and_in_order_over_a_clean_link()
    {
        var link = new LossyLink(5_000);
        for (var i = 0; i < 100; i++)
        {
            while (!link.A.TryEnqueue(Msg(i), out _))
                link.Run(link.NowUs + 1000);
        }
        link.Run(link.NowUs + 500_000);
        Assert.Equal(100, link.DeliveredToB.Count);
        for (var i = 0; i < 100; i++)
            Assert.Equal(Msg(i), link.DeliveredToB[i].Payload);
        Assert.Equal(0, link.A.Unacknowledged);
        Assert.Equal(100u, link.B.Received);
    }

    [Fact]
    public void A_lost_datagram_is_recovered_one_resend_interval_later()
    {
        var link = new LossyLink(50_000, dropAToB: i => i == 0);
        link.A.TryEnqueue(Msg(0), out _);
        link.Run(300_000);
        var delivered = Assert.Single(link.DeliveredToB);
        Assert.InRange(delivered.ArrivalUs, 50_000 + 16_667 - 1000, 50_000 + 16_667 + 1000);
    }

    [Fact]
    public void A_repeated_message_is_delivered_once_with_its_first_arrival_time()
    {
        var receiver = new ChannelDelivery();
        var datagram = Frame(0, (0, 5));
        var first = receiver.Receive(datagram, 10_000);
        var second = receiver.Receive(datagram, 30_000);
        var only = Assert.Single(first.Delivered);
        Assert.Equal(10_000, only.ArrivalUs);
        Assert.Empty(second.Delivered);
        Assert.True(second.Ok);
    }

    [Fact]
    public void A_message_held_out_of_order_keeps_its_first_arrival_time()
    {
        var receiver = new ChannelDelivery();
        Assert.Empty(receiver.Receive(Frame(0, (1, 11)), 5_000).Delivered);
        var receipt = receiver.Receive(Frame(0, (0, 10)), 9_000);
        Assert.Equal(2, receipt.Delivered.Count);
        Assert.Equal(new byte[] { 10 }, receipt.Delivered[0].Payload);
        Assert.Equal(9_000, receipt.Delivered[0].ArrivalUs);
        Assert.Equal(new byte[] { 11 }, receipt.Delivered[1].Payload);
        Assert.Equal(5_000, receipt.Delivered[1].ArrivalUs);
        Assert.Equal(2u, receiver.Received);
    }

    [Fact]
    public void The_sender_repeats_every_resend_interval_until_acknowledged()
    {
        var sender = new ChannelDelivery();
        sender.TryEnqueue(Msg(0), out _);
        Assert.Equal(long.MinValue, sender.NextPollUs);
        Assert.NotNull(sender.Poll(0));
        Assert.Equal(16_667, sender.NextPollUs);
        Assert.Null(sender.Poll(10_000));
        Assert.NotNull(sender.Poll(16_667));
        Assert.Equal(33_334, sender.NextPollUs);
    }

    [Fact]
    public void Nothing_to_send_means_no_next_poll()
    {
        var idle = new ChannelDelivery();
        Assert.Equal(long.MaxValue, idle.NextPollUs);
        Assert.Null(idle.Poll(1_000_000));
    }

    [Fact]
    public void Acknowledged_messages_are_no_longer_repeated()
    {
        var sender = new ChannelDelivery();
        sender.TryEnqueue(Msg(0), out _);
        sender.Poll(0);
        var receipt = sender.Receive(Frame(1), 5_000);
        Assert.True(receipt.AcknowledgementAdvanced);
        Assert.Equal(1u, sender.AcknowledgedByPeer);
        Assert.Equal(0, sender.Unacknowledged);
        Assert.Equal(long.MaxValue, sender.NextPollUs);
        Assert.Null(sender.Poll(100_000));
    }

    [Fact]
    public void An_acknowledgement_that_goes_backwards_is_ignored()
    {
        var sender = new ChannelDelivery();
        sender.TryEnqueue(Msg(0), out _);
        sender.TryEnqueue(Msg(1), out _);
        sender.Receive(Frame(2), 0);
        var receipt = sender.Receive(Frame(1), 1);
        Assert.True(receipt.Ok);
        Assert.False(receipt.AcknowledgementAdvanced);
        Assert.Equal(2u, sender.AcknowledgedByPeer);
    }

    [Fact]
    public void An_acknowledgement_is_sent_on_the_next_poll_after_new_messages_arrive()
    {
        var receiver = new ChannelDelivery();
        Assert.Null(receiver.Poll(0));
        receiver.Receive(Frame(0, (0, 1)), 100);
        Assert.Equal(long.MinValue, receiver.NextPollUs);
        var datagram = receiver.Poll(200);
        Assert.NotNull(datagram);
        var frame = ChannelFrame.Decode(datagram);
        Assert.Equal(1u, frame.Acknowledged);
        Assert.Empty(frame.Messages);
        Assert.Null(receiver.Poll(300));
    }

    [Fact]
    public void A_duplicate_makes_the_receiver_acknowledge_again_after_a_resend_interval()
    {
        var receiver = new ChannelDelivery();
        var datagram = Frame(0, (0, 1));
        receiver.Receive(datagram, 100);
        receiver.Poll(200);
        Assert.Null(receiver.Poll(300));
        receiver.Receive(datagram, 400);
        var due = 200 + ChannelLimits.ResendIntervalUs;
        Assert.Equal(due, receiver.NextPollUs);
        Assert.Null(receiver.Poll(due - 1));
        var again = receiver.Poll(due);
        Assert.NotNull(again);
        Assert.Equal(1u, ChannelFrame.Decode(again).Acknowledged);
        Assert.Equal(long.MaxValue, receiver.NextPollUs);
    }

    [Theory]
    [InlineData(25, 50), InlineData(16, 16)]
    public void Two_busy_ends_stay_under_the_flood_limit(int aEveryMs, int bEveryMs)
    {
        var link = new LossyLink(30_000);
        link.Run(10_000_000, now =>
        {
            if (now % (aEveryMs * 1000L) == 0)
                link.A.TryEnqueue(Msg((int)(now / 1000)), out _);
            if (now % (bEveryMs * 1000L) == 0)
                link.B.TryEnqueue(Msg((int)(now / 1000)), out _);
        });
        foreach (var sent in new[] { link.SentAToBAt, link.SentBToAAt })
            for (var second = 1; second < 10; second++)
                Assert.True(sent.Count(t => t >= second * 1_000_000L && t < (second + 1) * 1_000_000L) < 150, $"second {second}");
    }

    [Fact]
    public void The_sixty_fifth_unacknowledged_message_overflows()
    {
        var sender = new ChannelDelivery();
        for (var i = 0; i < ChannelLimits.MaxUnacknowledged; i++)
            Assert.True(sender.TryEnqueue(Msg(i), out var sequence) && sequence == (uint)i);
        Assert.False(sender.Overflowed);
        Assert.False(sender.TryEnqueue(Msg(64), out _));
        Assert.True(sender.Overflowed);
        Assert.Equal(64u, sender.Sent);
        Assert.Equal(64, sender.Unacknowledged);
    }

    [Fact]
    public void A_message_sixty_four_ahead_is_an_error()
    {
        var receiver = new ChannelDelivery();
        Assert.True(receiver.Receive(Frame(0, (63, 1)), 0).Ok);
        var receipt = receiver.Receive(Frame(0, (64, 1)), 0);
        Assert.False(receipt.Ok);
        Assert.Equal("sequence too far ahead", receipt.Error);
    }

    [Fact]
    public void An_acknowledgement_of_unsent_messages_is_an_error()
    {
        var sender = new ChannelDelivery();
        sender.TryEnqueue(Msg(0), out _);
        var receipt = sender.Receive(Frame(2), 0);
        Assert.False(receipt.Ok);
        Assert.Equal("acknowledges unsent messages", receipt.Error);
    }

    [Fact]
    public void A_malformed_datagram_is_an_error_not_an_exception()
    {
        var receipt = new ChannelDelivery().Receive(new byte[] { 9 }, 0);
        Assert.False(receipt.Ok);
        Assert.Empty(receipt.Delivered);
    }

    [Fact]
    public void An_oversized_or_empty_payload_throws()
    {
        var sender = new ChannelDelivery();
        Assert.Throws<ArgumentException>(() => sender.TryEnqueue([], out _));
        Assert.Throws<ArgumentException>(() => sender.TryEnqueue(new byte[1101], out _));
    }

    [Fact]
    public void Several_small_messages_share_one_datagram()
    {
        var sender = new ChannelDelivery();
        for (var i = 0; i < 5; i++)
            sender.TryEnqueue(Msg(i), out _);
        var frame = ChannelFrame.Decode(sender.Poll(0)!);
        Assert.Equal(5, frame.Messages.Count);
        Assert.Null(sender.Poll(1));
    }

    [Fact]
    public void Large_messages_go_one_per_datagram_without_a_busy_loop()
    {
        var sender = new ChannelDelivery();
        for (var i = 0; i < 3; i++)
            sender.TryEnqueue(new byte[1100], out _);
        var first = ChannelFrame.Decode(sender.Poll(0)!);
        Assert.Equal([0u], first.Messages.Select(m => m.Sequence));
        Assert.Null(sender.Poll(0));
        Assert.Equal(1u, sender.Carried);
        Assert.Equal(16_667, sender.NextPollUs);
        sender.Receive(Frame(1), 5_000);
        var next = ChannelFrame.Decode(sender.Poll(5_000)!);
        Assert.Equal([1u], next.Messages.Select(m => m.Sequence));
        Assert.Equal(2u, sender.Carried);
    }
}
