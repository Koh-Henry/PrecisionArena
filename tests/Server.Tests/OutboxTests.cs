using System.Collections.Generic;
using System.Threading.Tasks;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class OutboxTests
{
    [Fact]
    public void Outbox_refuses_frames_past_its_capacity()   // Review Focus 4
    {
        var outbox = new Outbox(2);
        Assert.True(outbox.TryPost(new byte[1]));
        Assert.True(outbox.TryPost(new byte[1]));
        Assert.False(outbox.TryPost(new byte[1]));
        Assert.True(outbox.Overflowed);
    }

    [Fact]
    public async Task Outbox_hands_frames_to_its_reader_in_order_until_completed()
    {
        var outbox = new Outbox(4);
        byte[] first = [1];
        byte[] second = [2];
        outbox.TryPost(first);
        outbox.TryPost(second);
        outbox.Complete();

        var read = new List<byte[]>();
        await foreach (var frame in outbox.Reader.ReadAllAsync())
        {
            read.Add(frame);
        }

        Assert.Equal([first, second], read);
        Assert.False(outbox.Overflowed);
    }

    [Fact]
    public void Posting_after_complete_is_refused_without_counting_as_overflow()
    {
        var outbox = new Outbox(4);
        outbox.Complete();

        Assert.False(outbox.TryPost(new byte[1]));
        Assert.False(outbox.Overflowed);
    }

    [Fact]
    public async Task After_an_overflow_nothing_more_is_posted()
    {
        var outbox = new Outbox(1);
        byte[] a = [1];
        Assert.True(outbox.TryPost(a));
        Assert.False(outbox.TryPost([2]));
        Assert.True(outbox.Overflowed);

        Assert.True(outbox.Reader.TryRead(out byte[]? read));
        Assert.Same(a, read);
        Assert.False(outbox.TryPost([3]));
        Assert.False(outbox.Reader.TryRead(out _));
        outbox.Complete();
        Assert.False(await outbox.Reader.WaitToReadAsync());
    }
}
