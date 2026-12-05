using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class RankedTargetSourceTests
{
    private static byte[] Key() => Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    [Theory]
    [InlineData(0, 427284, 148891, 7107631138185410720UL)]
    [InlineData(1, 426745, 92847, 16152619612139396767UL)]
    [InlineData(2, 86001, 48272, 8817547248627965953UL)]
    public void Vectors_match_the_independent_reference(int id, int cx, int cy, ulong seed) =>
        Assert.Equal(new TargetSpawn(id, 77, cx, cy, 0, seed), new RankedTargetSource(Key(), Ruleset.ChaosClickV1).Next(id, 77));

    [Fact]
    public void A_target_depends_only_on_the_key_and_id()
    {
        var source = new RankedTargetSource(Key(), Ruleset.ChaosClickV1);
        var early = source.Next(5, 0);
        var late = source.Next(5, 900);
        Assert.Equal(early with { SpawnTick = 900 }, late);
    }

    [Fact]
    public void Asking_out_of_order_gives_the_same_targets()
    {
        var inOrder = new RankedTargetSource(Key(), Ruleset.ChaosClickV1);
        var expected = Enumerable.Range(1, 3).Select(id => inOrder.Next(id, 0)).ToArray();

        var shuffled = new RankedTargetSource(Key(), Ruleset.ChaosClickV1);
        var actual = new[] { shuffled.Next(3, 0), shuffled.Next(1, 0), shuffled.Next(2, 0) };

        Assert.Equal(expected[2], actual[0]);
        Assert.Equal(expected[0], actual[1]);
        Assert.Equal(expected[1], actual[2]);
    }

    [Fact]
    public void Different_keys_give_different_targets()
    {
        var key = Key();
        key[0] = 0xFF;
        var original = new RankedTargetSource(Key(), Ruleset.ChaosClickV1).Next(0, 0);
        var changed = new RankedTargetSource(key, Ruleset.ChaosClickV1).Next(0, 0);

        Assert.NotEqual(original.Cx, changed.Cx);
        Assert.NotEqual(original.Cy, changed.Cy);
        Assert.NotEqual(original.MotionSeed, changed.MotionSeed);
    }

    [Fact]
    public void Centres_stay_inside_the_target_bounds()
    {
        var (minCx, maxCx, minCy, maxCy) = TargetBounds.For(32);
        var source = new RankedTargetSource(RankedTargetSource.NewRoundKey(), Ruleset.ChaosClickV1);

        for (int id = 0; id < 10_000; id++)
        {
            var t = source.Next(id, 0);
            Assert.InRange(t.Cx, minCx, maxCx);
            Assert.InRange(t.Cy, minCy, maxCy);
        }
    }

    [Theory]
    [InlineData(31)]
    [InlineData(33)]
    public void A_key_that_is_not_32_bytes_is_refused(int length)
    {
        Assert.Throws<ArgumentException>(() =>
            new RankedTargetSource(new byte[length], Ruleset.ChaosClickV1));
    }

    [Fact]
    public void A_ruleset_that_is_not_Chaos_is_refused()
    {
        Assert.Throws<ArgumentException>(() =>
            new RankedTargetSource(Key(), Ruleset.MovingClickV1));
    }

    [Fact]
    public void A_negative_id_is_refused()
    {
        var source = new RankedTargetSource(Key(), Ruleset.ChaosClickV1);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Next(-1, 0));
    }

    [Fact]
    public void New_round_keys_are_32_bytes_and_differ()
    {
        var a = RankedTargetSource.NewRoundKey();
        var b = RankedTargetSource.NewRoundKey();

        Assert.Equal(RankedTargetSource.KeyBytes, a.Length);
        Assert.Equal(RankedTargetSource.KeyBytes, b.Length);
        Assert.NotEqual(a, b);
    }
}
