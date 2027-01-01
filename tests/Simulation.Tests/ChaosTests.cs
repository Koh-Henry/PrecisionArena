using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class ChaosTests
{
    private static readonly (int MinCx, int MaxCx, int MinCy, int MaxCy) Bounds = TargetBounds.For(32);
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    private const long MaxStepSquared = 393_216L * 393_216;

    // The longest of the 256 rounded Q14 headings is (14256, 8076), up to symmetry.
    // Each component grows monotonically in magnitude up to speed 393216 = 24 * 16384.
    private const long MaxDrawSquared = 24L * 24 * (14_256L * 14_256 + 8_076L * 8_076);

    private static long LengthSquared(long x, long y) => x * x + y * y;

    private static TargetSpawn SpawnFor(ulong seed) => new PracticeTargetSource(seed, Rules).Next(0, 0);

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
    public void V1_preserves_the_rounded_spawn_velocity_until_the_first_step()
    {
        var motion = new ChaosMotion(SpawnFor(95_852), Rules);
        ChaosState spawn = motion.State;
        Assert.Equal((28_920L, -392_160L), (spawn.VxQ8, spawn.VyQ8));

        Assert.InRange(LengthSquared(spawn.VxQ8, spawn.VyQ8), MaxStepSquared + 1, MaxDrawSquared);

        motion.Step();
        ChaosState first = motion.State;
        Assert.Equal((27_029L, -381_403L), (first.VxQ8, first.VyQ8));
        Assert.InRange(LengthSquared(first.VxQ8, first.VyQ8), 0, MaxStepSquared);
    }

    [Fact]
    public void Stays_in_bounds_and_under_top_speed()
    {
        // Seed 269 reaches the speed correction on tick 3911. Seeds 1 through 200 miss it.
        foreach (int seed in Enumerable.Range(1, 200).Append(269).Append(95_852))
        {
            var m = new ChaosMotion(SpawnFor((ulong)seed), Rules);
            Assert.InRange(LengthSquared(m.State.VxQ8, m.State.VyQ8), 0, MaxDrawSquared);
            Assert.InRange(LengthSquared(m.State.DxQ8, m.State.DyQ8), 0, MaxDrawSquared);
            for (int i = 0; i < 7200; i++)
            {
                ChaosState before = m.State;
                m.Step();
                LogicalPoint c = m.Center;
                Assert.InRange(c.X, Bounds.MinCx, Bounds.MaxCx);
                Assert.InRange(c.Y, Bounds.MinCy, Bounds.MaxCy);
                ChaosState s = m.State;
                Assert.InRange(LengthSquared(s.VxQ8, s.VyQ8), 0, MaxStepSquared);
                Assert.InRange(LengthSquared(s.XQ8 - before.XQ8, s.YQ8 - before.YQ8), 0, MaxStepSquared);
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
            int lastChange = 0;
            for (int tick = 1; tick <= 7200; tick++)
            {
                int before = m.Changes;
                m.Step();
                if (m.Changes != before)
                {
                    Assert.Equal(before + 1, m.Changes);
                    Assert.InRange(tick - lastChange, 18, 60);
                    lastChange = tick;
                }
            }

            Assert.InRange(7200 - lastChange, 0, 59);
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

                long deltaSquared = LengthSquared(m.State.VxQ8 - before.VxQ8, m.State.VyQ8 - before.VyQ8);
                Assert.InRange(deltaSquared, 0, 10_923L * 10_923);
            }
        }
    }

    [Fact]
    public void Steering_toward_a_distant_velocity_advances_by_the_v1_acceleration()
    {
        var state = new ChaosState(240_000L * 256, 150_000L * 256, 0, 0, 60_000, 0, 10);
        var motion = new ChaosMotion(Rules, state, 1);
        motion.Step();

        Assert.Equal(state with { XQ8 = state.XQ8 + 10_923, VxQ8 = 10_923, Timer = 9 }, motion.State);
    }

    [Theory]
    [InlineData(12_288, 150_000, 1, 0)]
    [InlineData(479_232, 150_000, -1, 0)]
    [InlineData(240_000, 36_864, 0, 1)]
    [InlineData(240_000, 264_192, 0, -1)]
    public void Bounce_mirrors_and_points_away(int wallX, int wallY, int inwardX, int inwardY)
    {
        long x = wallX * 256L, y = wallY * 256L;
        long vx = 60_000L * inwardX, vy = 60_000L * inwardY;
        var state = new ChaosState(x + 100 * inwardX, y + 100 * inwardY, -vx, -vy, -vx, -vy, 10);
        var m = new ChaosMotion(Rules, state, 1);
        m.Step();

        Assert.Equal(new ChaosState(x + 59_900 * inwardX, y + 59_900 * inwardY, vx, vy, vx, vy, 9), m.State);
        Assert.Equal(1, m.Bounces);
    }

    private static RoundSimulation NewSim(ulong seed) => new(Rules, new PracticeTargetSource(seed, Rules));

    [Fact]
    public void Seed_seven_follows_the_v1_path_through_its_first_bounce()
    {
        // Independent Q8 calculation: at tick 5, Y reflects from 9,348,500 to 9,525,868.
        // The desired Y velocity already points into the arena and must keep its sign.
        var sim = NewSim(7);
        sim.AdvanceTo(4);
        Assert.Equal(new LogicalPoint(189_976, 37_279), sim.ActiveCenter);
        sim.AdvanceTo(5);
        Assert.Equal(new LogicalPoint(188_950, 37_210), sim.ActiveCenter);
        sim.AdvanceTo(6);
        Assert.Equal(new LogicalPoint(187_966, 37_965), sim.ActiveCenter);
    }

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
    public void ActiveCenter_advances_one_Chaos_step_per_tick()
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
