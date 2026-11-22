using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class ArchitectureTests
{
    [Fact]
    public void DevTools_has_no_engine_reference()
    {
        var referenced = typeof(PckReader).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Fact]
    public void No_shipped_assembly_references_DevTools()
    {
        foreach (string name in new[] { "PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol" })
        {
            AssemblyFacts facts = AssemblyInspector.Inspect(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
            Assert.DoesNotContain("PrecisionArena.DevTools", facts.References);
        }

        string root = RepoRoot();
        foreach (string project in new[] { "client/PrecisionArena.Client.csproj", "client/PrecisionArena.Client.sln" })
        {
            Assert.DoesNotContain("DevTools", File.ReadAllText(Path.Combine(root, project)), StringComparison.Ordinal);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory");
    }
}
