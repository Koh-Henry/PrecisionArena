using System;
using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Protocol_does_not_reference_Simulation_or_Godot()
    {
        var referenced = typeof(ProtocolVersion).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.Simulation");
        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.ClientCore");
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }
}
