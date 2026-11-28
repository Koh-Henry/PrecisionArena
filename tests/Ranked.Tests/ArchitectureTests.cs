using System;
using System.Linq;
using PrecisionArena.Ranked;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Ranked_references_only_system_and_Simulation()
    {
        var referenced = typeof(TimingRules).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        // "netstandard" appears only in the coverlet-instrumented build (its hit tracker).
        Assert.All(referenced, n => Assert.True(
            n is "PrecisionArena.Simulation" or "System" or "netstandard" || n.StartsWith("System.", StringComparison.Ordinal),
            $"unexpected reference {n}"));
    }
}
