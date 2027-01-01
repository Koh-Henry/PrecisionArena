using System;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class MovingAnyTests
{
    [Fact]
    public void Direction_table_is_rounded_cosine()
    {
        for (int k = 0; k < Directions.Count; k++)
        {
            Assert.Equal((int)Math.Round(16384 * Math.Cos(2 * Math.PI * k / 256), MidpointRounding.AwayFromZero), Directions.Cos(k));
            Assert.Equal(Directions.Cos((k + 192) & 255), Directions.Sin(k));
        }

        Assert.Equal(16384, Directions.Cos(0));
        Assert.Equal(0, Directions.Cos(64));
        Assert.Equal(11585, Directions.Cos(32));
        Assert.Equal(16384, Directions.Sin(64));
    }

    [Theory]
    [InlineData(3, 2, 2)]
    [InlineData(-3, 2, -2)]
    [InlineData(5, 4, 1)]
    [InlineData(-5, 4, -1)]
    [InlineData(6, 4, 2)]
    [InlineData(-6, 4, -2)]
    public void RoundDiv_rounds_half_away_from_zero(long n, long d, long expected) =>
        Assert.Equal(expected, IntMath.RoundDiv(n, d));

    [Theory]
    [InlineData(1, 512, 13)]
    [InlineData(63, 13, 512)]
    [InlineData(107, -446, 252)] // -14256 / 32 = -445.5
    [InlineData(129, -512, -13)]
    [InlineData(213, 252, -446)]
    public void Scaling_rounds_both_components_of_an_oblique_heading(int heading, long x, long y) =>
        Assert.Equal((x, y), Directions.Scaled(512, heading));

    [Fact]
    public void MovingAny_preset_is_pinned_and_valid()
    {
        Assert.Equal(new Ruleset(1, TargetMode.MovingAny, 120, 7200, 32, 120, 240), Ruleset.MovingAnyClickV1);
        Assert.Empty(RulesetValidator.Validate(Ruleset.MovingAnyClickV1));
        Assert.Contains(
            "MoveSpeed must be in [1, 4096] for MovingAny mode",
            RulesetValidator.Validate(Ruleset.MovingAnyClickV1 with { MoveSpeed = 0 }));
    }

    [Fact]
    public void Every_heading_moves_at_240_units_per_second_within_one_percent()
    {
        for (int h = 0; h < Directions.Count; h++)
        {
            (long vx, long vy) = Directions.Scaled(512, h); // 240 u/s x 256 / 120 = 512 subunits per tick
            Assert.InRange(Math.Sqrt(vx * vx + vy * vy), 512 * 0.99, 512 * 1.01);
        }
    }

    [Fact]
    public void Generator_draws_cx_cy_heading()
    {
        var rng = new PracticeRngV1(0);
        var b = TargetBounds.For(32);
        int cx = rng.NextInt32(b.MinCx, b.MaxCx + 1), cy = rng.NextInt32(b.MinCy, b.MaxCy + 1), heading = rng.NextInt32(0, 256);
        Assert.Equal(new TargetSpawn(0, 0, cx, cy, heading), new PracticeTargetSource(0, Ruleset.MovingAnyClickV1).Next(0, 0));
    }

    [Fact]
    public void Closed_form_matches_a_stepped_mirror_reference_and_stays_in_bounds()
    {
        Ruleset rules = Ruleset.MovingAnyClickV1;
        var b = TargetBounds.For(rules.TargetRadius);
        for (ulong seed = 1; seed <= 50; seed++)
        {
            TargetSpawn spawn = new PracticeTargetSource(seed, rules).Next(0, 0);
            (long vx, long vy) = Directions.Scaled(512, spawn.Dir);
            long x = spawn.Cx, y = spawn.Cy;
            for (int t = 0; t <= 1200; t++)
            {
                if (t > 0)
                {
                    x += vx;
                    if (x < b.MinCx) { x = 2L * b.MinCx - x; vx = -vx; }
                    if (x > b.MaxCx) { x = 2L * b.MaxCx - x; vx = -vx; }
                    y += vy;
                    if (y < b.MinCy) { y = 2L * b.MinCy - y; vy = -vy; }
                    if (y > b.MaxCy) { y = 2L * b.MaxCy - y; vy = -vy; }
                }

                LogicalPoint c = TargetMotion.Center(spawn, rules, t);
                Assert.Equal(new LogicalPoint((int)x, (int)y), c);
                Assert.InRange(c.X, b.MinCx, b.MaxCx);
                Assert.InRange(c.Y, b.MinCy, b.MaxCy);
            }
        }
    }

    [Fact]
    public void Largest_legal_radius_still_allows_reflection_on_both_axes()
    {
        Ruleset rules = Ruleset.MovingAnyClickV1 with { TargetRadius = 64 };
        Assert.Empty(RulesetValidator.Validate(rules));
        var corner = new TargetSpawn(0, 0, 471_040, 256_000, 32);

        Assert.Equal(new LogicalPoint(470_678, 255_638), TargetMotion.Center(corner, rules, 1));
    }

    [Fact]
    public void Shots_hit_the_moving_centre_including_y()
    {
        Ruleset rules = Ruleset.MovingAnyClickV1;
        bool yMoved = false;
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var sim = new RoundSimulation(rules, new PracticeTargetSource(seed, rules));
            sim.AdvanceTo(30);
            LogicalPoint c = sim.ActiveCenter!.Value;
            yMoved |= c.Y != sim.ActiveTarget!.Value.Cy;
            Assert.Equal(ShotStatus.Hit, sim.Submit(new AcceptedShot(0, 30, c.X, c.Y)).Status);
        }

        Assert.True(yMoved);
    }

    [Fact]
    public void Chaos_has_no_closed_form_centre() =>
        Assert.Throws<InvalidOperationException>(() =>
            TargetMotion.Center(new TargetSpawn(0, 0, 20000, 20000, 0), Ruleset.MovingAnyClickV1 with { Mode = TargetMode.Chaos }, 1));
}
