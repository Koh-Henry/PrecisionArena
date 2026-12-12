using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class MessageRateLimiterTests
{
    [Fact]
    public void Forty_messages_in_one_instant_pass_and_the_41st_fails()
    {
        var limiter = new MessageRateLimiter(40, 20);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(limiter.TryCount(0, false));
        }

        Assert.False(limiter.TryCount(0, false));
        Assert.False(limiter.LastRefusalWasShots);
    }

    [Fact]
    public void Twenty_shots_pass_and_the_21st_fails_within_a_second()
    {
        var limiter = new MessageRateLimiter(40, 20);
        for (int i = 0; i < 20; i++)
        {
            Assert.True(limiter.TryCount(i * 1000L, true));
        }

        Assert.False(limiter.TryCount(999_999, true));
        Assert.True(limiter.LastRefusalWasShots);
    }

    [Fact]
    public void The_window_slides_after_one_second()
    {
        var limiter = new MessageRateLimiter(40, 20);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(limiter.TryCount(0, false));
        }

        Assert.False(limiter.TryCount(999_999, false));
        Assert.True(limiter.TryCount(1_000_000, false));
    }

    [Fact]
    public void A_refused_message_is_not_counted()
    {
        var limiter = new MessageRateLimiter(40, 20);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(limiter.TryCount(0, false));
        }

        Assert.False(limiter.TryCount(500_000, false));
        for (int i = 0; i < 40; i++)
        {
            Assert.True(limiter.TryCount(1_499_999, false));
        }

        Assert.False(limiter.TryCount(1_499_999, false));
    }

    [Fact]
    public void An_arrival_earlier_than_the_last_counts_as_the_last()
    {
        var limiter = new MessageRateLimiter(40, 20);
        Assert.True(limiter.TryCount(1_000_000, false));
        for (int i = 0; i < 20; i++)
        {
            // Stamped long before the latest arrival, so counted at 1_000_000.
            Assert.True(limiter.TryCount(10, true));
        }

        // Counted at their own stamp these would have left the window by now.
        Assert.False(limiter.TryCount(1_500_000, true));
    }

    [Fact]
    public void A_refused_shot_leaves_the_message_count_alone()
    {
        var limiter = new MessageRateLimiter(40, 2);
        Assert.True(limiter.TryCount(0, true));
        Assert.True(limiter.TryCount(0, true));
        Assert.False(limiter.TryCount(0, true));
        for (int i = 0; i < 38; i++)
        {
            Assert.True(limiter.TryCount(0, false));
        }

        Assert.False(limiter.TryCount(0, false));
    }
}
