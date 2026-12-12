using System;
using System.Linq;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class ReceiveBackoffTests
{
    [Fact]
    public void Delays_double_from_one_to_a_hundred_milliseconds()
    {
        var backoff = new ReceiveBackoff();

        var delays = Enumerable.Range(0, 9).Select(i => backoff.Failed(out _).TotalMilliseconds).ToArray();

        Assert.Equal([1.0, 2, 4, 8, 16, 32, 64, 100, 100], delays);
    }

    [Fact]
    public void Logging_happens_on_the_first_failure_and_every_hundredth()
    {
        var backoff = new ReceiveBackoff();
        var logged = Enumerable.Range(1, 250).Where(_ =>
        {
            backoff.Failed(out var log);
            return log;
        }).ToArray();

        Assert.Equal([1, 100, 200], logged);
    }

    [Fact]
    public void Success_resets_the_delay_and_the_count()
    {
        var backoff = new ReceiveBackoff();
        for (var i = 0; i < 50; i++)
        {
            backoff.Failed(out _);
        }

        backoff.Succeeded();

        Assert.Equal(TimeSpan.FromMilliseconds(1), backoff.Failed(out var log));
        Assert.True(log);
        for (var i = 0; i < 98; i++)
        {
            backoff.Failed(out var again);
            Assert.False(again);
        }

        backoff.Failed(out var hundredth);
        Assert.True(hundredth);
    }
}
