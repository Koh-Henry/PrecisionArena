using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class ProtocolVersionTests
{
    [Fact]
    public void Current_is_1()
    {
        Assert.Equal(1, ProtocolVersion.Current);
    }

    [Fact]
    public void IsSupported_accepts_only_current()
    {
        Assert.True(ProtocolVersion.IsSupported(1));
        Assert.False(ProtocolVersion.IsSupported(2));
    }
}
