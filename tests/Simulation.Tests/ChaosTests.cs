using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class ChaosTests
{
    private static readonly (int MinCx, int MaxCx, int MinCy, int MaxCy) Bounds = TargetBounds.For(32);
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    private static TargetSpawn SpawnFor(ulong seed, int tick = 0)
    {
        var rng = new PracticeRngV1(seed);
        return new TargetSpawn(0, tick, rng.NextInt32(Bounds.MinCx, Bounds.MaxCx + 1), rng.NextInt32(Bounds.MinCy, Bounds.MaxCy + 1), 0, rng.NextUInt64());
    }

    [Fact]
    public void Chaos_preset_is_pinned_and_valid()
    {
        Assert.Equal(new Ruleset(1, TargetMode.Chaos, 120, 7200, 32, 7200, 720), Ruleset.ChaosClickV1);
        Assert.Empty(RulesetValidator.Validate(Ruleset.ChaosClickV1));
    }

    [Fact]
    public void Chaos_rules_are_fixed()
    {
        Assert.Contains("TickRate must be 120 for Chaos mode", RulesetValidator.Validate(Rules with { TickRate = 60 }));
        Assert.Contains("MoveSpeed must be 720 for Chaos mode", RulesetValidator.Validate(Rules with { MoveSpeed = 240 }));
        Assert.Contains("LifetimeTicks must equal DurationTicks for Chaos mode", RulesetValidator.Validate(Rules with { LifetimeTicks = 120 }));
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1L, 1L)]
    [InlineData(2L, 2L)]
    [InlineData(4L, 2L)]
    [InlineData(5L, 3L)]
    [InlineData(16L, 4L)]
    [InlineData(17L, 5L)]
    [InlineData(1_000_000_000_000L, 1_000_000L)]
    [InlineData(1_000_000_000_001L, 1_000_001L)]
    public void CeilSqrt_is_the_smallest_root_not_below(long value, long expected) =>
        Assert.Equal(expected, IntMath.CeilSqrt(value));

    [Fact]
    public void Generator_draws_cx_cy_motion_seed()
    {
        var rng = new PracticeRngV1(0);
        int cx = rng.NextInt32(Bounds.MinCx, Bounds.MaxCx + 1), cy = rng.NextInt32(Bounds.MinCy, Bounds.MaxCy + 1);
        ulong seed = rng.NextUInt64();
        Assert.Equal(new TargetSpawn(0, 0, cx, cy, 0, seed), new PracticeTargetSource(0, Rules).Next(0, 0));
    }

    private static (int, int)[] Path(ulong seed)
    {
        var m = new ChaosMotion(SpawnFor(seed), Rules);
        var path = new (int, int)[7200];
        for (int i = 0; i < path.Length; i++)
        {
            m.Step();
            path[i] = (m.Center.X, m.Center.Y);
        }

        return path;
    }

    [Fact]
    public void Same_seed_same_path() => Assert.Equal(Path(5), Path(5));

    [Fact]
    public void Different_seed_different_path() => Assert.NotEqual(Path(5), Path(6));

    [Fact]
    public void Stays_in_bounds_and_under_top_speed()
    {
        long max = ChaosMotion.SpeedMaxQ8 * ChaosMotion.SpeedMaxQ8;
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var m = new ChaosMotion(SpawnFor(seed), Rules);
            for (int i = 0; i < 7200; i++)
            {
                m.Step();
                LogicalPoint c = m.Center;
                Assert.InRange(c.X, Bounds.MinCx, Bounds.MaxCx);
                Assert.InRange(c.Y, Bounds.MinCy, Bounds.MaxCy);
                ChaosState s = m.State;
                Assert.True(s.VxQ8 * s.VxQ8 + s.VyQ8 * s.VyQ8 <= max);
            }
        }
    }

    [Fact]
    public void Changes_every_18_to_60_ticks_and_snaps_about_a_third()
    {
        int changes = 0, snaps = 0;
        for (ulong seed = 1; seed <= 100; seed++)
        {
            var m = new ChaosMotion(SpawnFor(seed), Rules);
            for (int i = 0; i < 7200; i++)
            {
                m.Step();
            }

            Assert.InRange(m.Changes, 119, 400);
            changes += m.Changes;
            snaps += m.Snaps;
        }

        Assert.InRange((double)snaps / changes, 0.30, 0.37);
    }

    [Fact]
    public void Steering_is_rate_limited()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var m = new ChaosMotion(SpawnFor(seed), Rules);
            for (int i = 0; i < 7200; i++)
            {
                ChaosState before = m.State;
                int snaps = m.Snaps, bounces = m.Bounces;
                m.Step();
                if (m.Snaps != snaps || m.Bounces != bounces)
                {
                    continue;
                }

                double dv = Math.Sqrt(Math.Pow(m.State.VxQ8 - before.VxQ8, 2) + Math.Pow(m.State.VyQ8 - before.VyQ8, 2));
                Assert.True(dv <= ChaosMotion.AccelQ8 + 2, $"seed {seed} step {i}: {dv}");
            }
        }
    }

    [Fact]
    public void Bounce_mirrors_and_points_away()
    {
        var state = new ChaosState(Bounds.MinCx * 256L + 100, 150_000L * 256, -60_000, 0, -60_000, 0, 10);
        var m = new ChaosMotion(Rules, state, 1);
        m.Step();
        Assert.True(m.State.XQ8 >= Bounds.MinCx * 256L);
        Assert.True(m.State.VxQ8 > 0);
        Assert.True(m.State.DxQ8 > 0);
        Assert.Equal(1, m.Bounces);
    }

    private static RoundSimulation NewSim(ulong seed) => new(Rules, new PracticeTargetSource(seed, Rules));

    [Fact]
    public void Round_chaos_targets_never_expire_and_respawn_on_the_next_tick()
    {
        var sim = NewSim(3);
        sim.AdvanceTo(7199);
        Assert.Single(sim.TargetEvents);

        var hitSim = NewSim(3);
        hitSim.AdvanceTo(100);
        LogicalPoint c = hitSim.ActiveCenter!.Value;
        Assert.Equal(ShotStatus.Hit, hitSim.Submit(new AcceptedShot(0, 100, c.X, c.Y)).Status);
        Assert.Null(hitSim.ActiveCenter);
        hitSim.AdvanceTo(101);
        Assert.Equal(2, hitSim.TargetEvents.Count);
        TargetSpawn next = hitSim.TargetEvents[1];
        Assert.Equal(1, next.Id);
        Assert.Equal(101, next.SpawnTick);
        Assert.NotEqual(hitSim.TargetEvents[0].MotionSeed, next.MotionSeed);

        hitSim.AdvanceTo(7200);
        Assert.Equal(0, hitSim.Result.Expired);
    }

    [Fact]
    public void ActiveCenter_equals_an_independent_stepper()
    {
        var sim = NewSim(9);
        sim.AdvanceTo(0);
        TargetSpawn spawn = sim.ActiveTarget!.Value;
        var stepper = new ChaosMotion(spawn, Rules);
        for (int t = 1; t <= 3000; t++)
        {
            sim.AdvanceTo(t);
            stepper.Step();
            Assert.Equal(stepper.Center, sim.ActiveCenter);
        }
    }

    [Fact]
    public void CenterOf_throws_for_chaos()
    {
        var sim = NewSim(1);
        Assert.Throws<InvalidOperationException>(() => sim.CenterOf(sim.ActiveTarget!.Value, 1));
    }
}
