using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ArchitectureTests
{
    [Fact]
    public void ClientCore_references_only_system_Simulation_and_Protocol()
    {
        var referenced = typeof(ISessionClient).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        // "netstandard" appears only in the coverlet-instrumented build (its hit tracker).
        Assert.All(referenced, n => Assert.True(
            n is "PrecisionArena.Simulation" or "PrecisionArena.Protocol" or "System" or "netstandard" || n.StartsWith("System.", StringComparison.Ordinal),
            $"unexpected reference {n}"));
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("client/features")]
    [InlineData("client/input")]
    [InlineData("client/instrumentation")]
    public void Views_do_not_use_Simulation_types(string folder)
    {
        string dir = Path.Combine(RepoRoot(), folder);
        string[] files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories) : Array.Empty<string>();

        foreach (string file in files)
        {
            Assert.DoesNotContain("PrecisionArena.Simulation", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory");
    }
}
