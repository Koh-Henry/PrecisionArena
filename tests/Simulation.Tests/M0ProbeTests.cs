using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class M0ProbeTests
{
    [Fact]
    public void Add_returns_sum()
    {
        Assert.Equal(M0Probe.ExpectedSum, M0Probe.Add(40, 2));
    }

    [Fact]
    public void Add_throws_on_overflow()
    {
        Assert.Throws<System.OverflowException>(() => M0Probe.Add(int.MaxValue, 1));
    }
}
