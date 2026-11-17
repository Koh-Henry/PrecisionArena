using System;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public sealed class PracticeRngV1Tests
{
    private static ulong[] Draw64(ulong seed, int count)
    {
        var rng = new PracticeRngV1(seed);
        var values = new ulong[count];
        for (var i = 0; i < count; i++)
            values[i] = rng.NextUInt64();
        return values;
    }

    private static int[] DrawInt(int min, int max, int count)
    {
        var rng = new PracticeRngV1(0);
        var values = new int[count];
        for (var i = 0; i < count; i++)
            values[i] = rng.NextInt32(min, max);
        return values;
    }

    [Fact]
    public void Seed_zero_matches_pinned_vector() =>
        Assert.Equal([0xE220A8397B1DCDAFUL, 0x6E789E6AA1B965F4UL, 0x06C45D188009454FUL], Draw64(0, 3));

    [Fact]
    public void Seed_one_matches_pinned_vector() =>
        Assert.Equal([0x910A2DEC89025CC1UL, 0xBEEB8DA1658EEC67UL, 0xF893A2EEFB32555EUL], Draw64(1, 3));

    [Fact]
    public void Small_range_matches_pinned_vector() => Assert.Equal([8, 4, 0], DrawInt(0, 10, 3));

    [Fact]
    public void Spawn_x_range_matches_pinned_vector() =>
        Assert.Equal([424745, 213787, 24631], DrawInt(12288, 479233, 3));

    [Fact]
    public void Direction_range_matches_pinned_vector() => Assert.Equal([1, 0, 0], DrawInt(0, 2, 3));

    // n = 1431655766 gives t = 1431655764; the 5th raw draw is rejected, so the 5th value
    // comes from the 6th raw draw. This vector exercises the rejection loop.
    [Fact]
    public void Rejection_vector_matches_pinned_values() =>
        Assert.Equal([1264597011, 617799544, 37844061, 1389968781, 468617817], DrawInt(0, 1431655766, 5));

    [Fact]
    public void Same_seed_gives_same_sequence() =>
        Assert.Equal(Draw64(12345, 16), Draw64(12345, 16));

    [Fact]
    public void Different_seeds_give_different_sequences() =>
        Assert.NotEqual(Draw64(1, 4), Draw64(2, 4));

    [Fact]
    public void Negative_minimum_stays_in_range()
    {
        var rng = new PracticeRngV1(7);
        for (var i = 0; i < 1000; i++)
        {
            var v = rng.NextInt32(-5, 5);
            Assert.InRange(v, -5, 4);
        }
    }

    [Fact]
    public void Largest_allowed_range_is_accepted()
    {
        var rng = new PracticeRngV1(7);
        var v = rng.NextInt32(0, int.MaxValue);
        Assert.InRange(v, 0, int.MaxValue - 1);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(-1, int.MaxValue)]
    public void Invalid_range_throws(int min, int max)
    {
        var rng = new PracticeRngV1(0);
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextInt32(min, max));
    }
}
