using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Simulation_does_not_reference_Protocol_or_Godot()
    {
        var referenced = typeof(Ruleset).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.Protocol");
        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.ClientCore");
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }
}
