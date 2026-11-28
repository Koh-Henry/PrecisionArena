using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class ChaosFollowerTests
{
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;
    private static readonly TargetSpawn Spawn = new(0, 0, 200_000, 150_000, 0, 0x1234_5678_9ABC_DEF0UL);

    [Fact]
    public void Follower_reproduces_a_whole_target_life_from_spawn_and_change_states()
    {
        var seeded = new ChaosMotion(Spawn, Rules);
        var follower = ChaosMotion.Follower(Rules, seeded.State);
        int changes = 0;
        for (int tick = 1; tick < Rules.DurationTicks; tick++)
        {
            seeded.Step();
            if (seeded.Changes != changes) { changes = seeded.Changes; follower = ChaosMotion.Follower(Rules, seeded.State); }
            else { follower.Step(); }
            Assert.Equal(seeded.State with { Timer = 0 }, follower.State with { Timer = 0 });
        }
        Assert.True(changes > 100);
    }

    [Fact]
    public void Follower_never_draws_within_a_round()
    {
        var follower = ChaosMotion.Follower(Rules, new ChaosMotion(Spawn, Rules).State with { Timer = 1 });
        for (int i = 0; i < Rules.DurationTicks; i++) follower.Step();
        Assert.Equal(0, follower.Changes);
        Assert.Equal(0, follower.Snaps);
    }
}
