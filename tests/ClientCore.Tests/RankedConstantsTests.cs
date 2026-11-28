using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public sealed class RankedConstantsTests
{
    [Fact]
    public void Round_duration_matches_the_chaos_ruleset() =>
        Assert.Equal(RankedProtocol.DurationTicks, Ruleset.ChaosClickV1.DurationTicks);

    [Fact]
    public void Max_speed_matches_chaos_motion() =>
        Assert.Equal(RankedProtocol.MaxSpeedQ8, ChaosMotion.SpeedMaxQ8);
}
