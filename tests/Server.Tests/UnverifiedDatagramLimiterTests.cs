using System.Net;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class UnverifiedDatagramLimiterTests
{
    private const long SecondUs = 1_000_000;
    private static readonly IPAddress A = IPAddress.Parse("10.0.0.1");

    private static IPAddress Nth(int i) => new([10, 1, (byte)(i >> 8), (byte)i]);

    [Fact]
    public void Ten_from_one_address_pass_and_the_eleventh_is_dropped()
    {
        var limiter = new UnverifiedDatagramLimiter(10);

        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryCount(A, 100 * i), $"Datagram {i + 1} was dropped.");
        }

        Assert.False(limiter.TryCount(A, 1000));
        Assert.False(limiter.TryCount(A, 2000));
    }

    [Fact]
    public void A_new_second_starts_a_new_count()
    {
        var limiter = new UnverifiedDatagramLimiter(10);
        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryCount(A, 0));
        }

        Assert.False(limiter.TryCount(A, SecondUs - 1));
        Assert.True(limiter.TryCount(A, SecondUs));
    }

    [Fact]
    public void Addresses_are_counted_apart()
    {
        var limiter = new UnverifiedDatagramLimiter(10);
        var b = IPAddress.Parse("10.0.0.2");
        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryCount(A, 0));
        }

        Assert.False(limiter.TryCount(A, 0));
        Assert.True(limiter.TryCount(b, 0));
    }

    [Fact]
    public void Stale_entries_are_pruned_to_make_room()
    {
        var limiter = new UnverifiedDatagramLimiter(10);
        for (var i = 0; i < UnverifiedDatagramLimiter.MaxTrackedAddresses; i++)
        {
            Assert.True(limiter.TryCount(Nth(i), 0));
        }

        Assert.True(limiter.TryCount(IPAddress.Parse("10.9.9.9"), SecondUs));
    }

    [Fact]
    public void A_full_table_of_live_entries_refuses_a_new_address()
    {
        var limiter = new UnverifiedDatagramLimiter(10);
        for (var i = 0; i < UnverifiedDatagramLimiter.MaxTrackedAddresses; i++)
        {
            Assert.True(limiter.TryCount(Nth(i), 0));
        }

        Assert.False(limiter.TryCount(IPAddress.Parse("10.9.9.9"), SecondUs - 1));

        // Addresses already in the table still count as before.
        Assert.True(limiter.TryCount(Nth(5), SecondUs - 1));
    }
}
