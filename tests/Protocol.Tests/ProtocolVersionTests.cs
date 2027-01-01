using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class ProtocolVersionTests
{
    [Fact]
    public void Ranked_wire_v3_keeps_the_v1_endpoint()
    {
        Assert.Equal(3, RankedProtocol.Version);
        Assert.Equal("/ranked/v1", RankedProtocol.Path);
    }

    [Fact]
    public void Practice_schema_version_is_one() => Assert.Equal(1, ProtocolVersion.Current);
}
