using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class GenerationAndMotionTests
{
    private static readonly Ruleset Static = Ruleset.StaticClickV1;
    private static readonly Ruleset Moving = Ruleset.MovingClickV1;

    // r = 32: MinCx = 12288, MaxCx = 479232, one tick of motion = 512 subunits.
    private const int MinCx = 12_288;
    private const int MaxCx = 479_232;

    [Fact]
    public void Practice_source_seed_0_matches_pinned_first_targets()
    {
        var source = new PracticeTargetSource(0, Static);

        Assert.Equal(new TargetSpawn(0, 0, 424_745, 134_962, -1), source.Next(0, 0));
        Assert.Equal(new TargetSpawn(1, 121, 465_636, 61_039, -1), source.Next(1, 121));
        Assert.Equal(new TargetSpawn(2, 242, 93_474, 212_258, -1), source.Next(2, 242));
    }

    [Fact]
    public void Practice_source_makes_cx_then_cy_then_dir_draws()
    {
        var rng = new PracticeRngV1(99);
        int cx = rng.NextInt32(MinCx, MaxCx + 1);
        int cy = rng.NextInt32(36_864, 264_192 + 1);
        int dir = rng.NextInt32(0, 2) == 0 ? -1 : 1;
        int cx2 = rng.NextInt32(MinCx, MaxCx + 1);

        var source = new PracticeTargetSource(99, Static);

        Assert.Equal(new TargetSpawn(0, 5, cx, cy, dir), source.Next(0, 5));
        Assert.Equal(cx2, source.Next(1, 6).Cx);
    }

    [Fact]
    public void Static_and_moving_modes_draw_identically()
    {
        var a = new PracticeTargetSource(0, Static);
        var b = new PracticeTargetSource(0, Moving);

        for (int id = 0; id < 20; id++)
        {
            Assert.Equal(a.Next(id, id * 121), b.Next(id, id * 121));
        }
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void Generated_targets_stay_inside_the_bounds(int radius)
    {
        Ruleset rules = Static with { TargetRadius = radius };
        var bounds = TargetBounds.For(radius);
        var source = new PracticeTargetSource(123, rules);
        var dirs = new HashSet<int>();

        for (int id = 0; id < 2_000; id++)
        {
            TargetSpawn t = source.Next(id, 0);
            Assert.InRange(t.Cx, bounds.MinCx, bounds.MaxCx);
            Assert.InRange(t.Cy, bounds.MinCy, bounds.MaxCy);
            dirs.Add(t.Dir);
        }

        Assert.Equal(new HashSet<int> { -1, 1 }, dirs);
    }

    [Fact]
    public void Replay_source_returns_recorded_targets_by_id_then_throws()
    {
        var spawns = new[]
        {
            new TargetSpawn(0, 0, 20_000, 40_000, 1),
            new TargetSpawn(1, 121, 30_000, 50_000, -1),
        };
        var source = new ReplayTargetSource(spawns);

        Assert.Equal(spawns[0], source.Next(0, 0));
        Assert.Equal(spawns[1], source.Next(1, 999));
        Assert.Throws<InvalidOperationException>(() => source.Next(2, 242));
    }

    [Fact]
    public void Round_assigns_identity_and_timing_even_when_a_source_returns_recorded_metadata()
    {
        var recorded = new TargetSpawn(12, 71, 200_000, 150_000, 0, 42);
        var sim = new RoundSimulation(Ruleset.ChaosClickV1, new ReplayTargetSource([recorded]));

        Assert.Equal(recorded with { Id = 0, SpawnTick = 0 }, Assert.Single(sim.TargetEvents));
    }

    [Fact]
    public void Static_motion_returns_cx_at_every_tick()
    {
        var s = new TargetSpawn(0, 10, 77_777, 50_000, 1);

        Assert.Equal(77_777, TargetMotion.CenterX(s, Static, 10));
        Assert.Equal(77_777, TargetMotion.CenterX(s, Static, 130));
        Assert.Equal(77_777, TargetMotion.CenterX(s, Static, 3_600_000));
    }

    [Theory]
    [InlineData(0, MinCx)]
    [InlineData(1, 12_800)]
    [InlineData(911, 478_720)]
    [InlineData(912, MaxCx)]
    [InlineData(913, MaxCx - 512)]
    [InlineData(1_824, MinCx)]
    [InlineData(1_825, 12_800)]
    public void Moving_target_starting_at_the_left_wall_reflects_exactly_on_the_right_wall(int tick, int expected)
    {
        var s = new TargetSpawn(0, 0, MinCx, 50_000, 1);

        Assert.Equal(expected, TargetMotion.CenterX(s, Moving, tick));
    }

    [Fact]
    public void Moving_target_with_negative_direction_reflects_off_the_left_wall()
    {
        var atLeft = new TargetSpawn(0, 0, MinCx, 50_000, -1);
        var atRight = new TargetSpawn(0, 0, MaxCx, 50_000, -1);
        var atRightGoingRight = new TargetSpawn(0, 0, MaxCx, 50_000, 1);

        Assert.Equal(12_800, TargetMotion.CenterX(atLeft, Moving, 1));
        Assert.Equal(13_312, TargetMotion.CenterX(atLeft, Moving, 2));
        Assert.Equal(MaxCx - 512, TargetMotion.CenterX(atRight, Moving, 1));
        Assert.Equal(MaxCx - 512, TargetMotion.CenterX(atRightGoingRight, Moving, 1));
        Assert.Equal(MaxCx - 1_024, TargetMotion.CenterX(atRightGoingRight, Moving, 2));
    }

    [Fact]
    public void Moving_motion_is_exact_for_very_large_elapsed_ticks()
    {
        var s = new TargetSpawn(0, 0, MinCx, 50_000, 1);

        // 3,600,000 ticks * 512 = 1,843,200,000 subunits; period 933,888; remainder 638,976 > span 466,944, so it reflects to 933,888 - 638,976 = 294,912.
        Assert.Equal(MinCx + 294_912, TargetMotion.CenterX(s, Moving, 3_600_000));
    }

    [Fact]
    public void Closed_form_matches_a_per_tick_bouncing_reference()
    {
        long span = MaxCx - MinCx;
        foreach (var (startOffset, dir) in new[] { (0L, 1), (0L, -1), (span, 1), (span, -1), (123_456L, 1), (123_456L, -1) })
        {
            var s = new TargetSpawn(0, 7, (int)(MinCx + startOffset), 50_000, dir);
            long pos = startOffset;
            int d = dir;
            for (int t = 0; t <= 5_000; t++)
            {
                Assert.Equal((int)(MinCx + pos), TargetMotion.CenterX(s, Moving, 7 + t));
                pos += d * 512L;
                if (pos > span)
                {
                    pos = 2 * span - pos;
                    d = -d;
                }
                else if (pos < 0)
                {
                    pos = -pos;
                    d = -d;
                }
            }
        }
    }

    [Fact]
    public void Velocity_scales_with_tick_rate()
    {
        Ruleset at60 = Moving with { TickRate = 60 };
        var s = new TargetSpawn(0, 0, MinCx, 50_000, 1);

        Assert.Equal(MinCx + 1_024, TargetMotion.CenterX(s, at60, 1));
    }
}
