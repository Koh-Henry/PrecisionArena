using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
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

    [Fact]
    public void ClientCore_references_no_package_assembly()
    {
        var referenced = typeof(ISessionClient).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        // DTLS (BouncyCastle) belongs to the channel adapter.
        Assert.DoesNotContain(referenced, n => n.StartsWith("BouncyCastle", StringComparison.Ordinal));
    }

    [Fact]
    public void The_game_references_only_the_shared_libraries_and_ranked_adapters()
    {
        string project = File.ReadAllText(Path.Combine(RepoRoot(), "client", "PrecisionArena.Client.csproj"));

        Assert.Contains("PrecisionArena.ClientCore.Channel.csproj", project);
        Assert.Contains("PrecisionArena.ClientCore.Steam.csproj", project);
        Assert.DoesNotContain("Steamworks.NET", project);
        Assert.DoesNotContain("BouncyCastle", project);

        var xml = XDocument.Parse(project);
        Assert.Empty(xml.Descendants("PackageReference"));
        string[] expected =
        [
            "../shared/ClientCore.Channel/PrecisionArena.ClientCore.Channel.csproj",
            "../shared/ClientCore.Steam/PrecisionArena.ClientCore.Steam.csproj",
            "../shared/ClientCore/PrecisionArena.ClientCore.csproj",
            "../shared/Protocol/PrecisionArena.Protocol.csproj",
            "../shared/Simulation/PrecisionArena.Simulation.csproj",
        ];
        Assert.Equal(expected, xml.Descendants("ProjectReference").Select(p => (string?)p.Attribute("Include")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Only_ClientCore_Steam_references_steamworks()
    {
        // The ranked assembly is covered in ClientCore.Steam.Tests, which can reference it.
        foreach (var assembly in new[] { typeof(ISessionClient).Assembly, typeof(PrecisionArena.Protocol.ProtocolVersion).Assembly, typeof(PrecisionArena.Simulation.CircleHitTest).Assembly })
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), n => (n.Name ?? string.Empty).StartsWith("Steamworks", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Core_protocol_and_simulation_are_isolated_from_platform_adapters()
    {
        foreach (var assembly in new[] { typeof(ISessionClient).Assembly, typeof(PrecisionArena.Protocol.ProtocolVersion).Assembly, typeof(PrecisionArena.Simulation.CircleHitTest).Assembly })
        {
            var references = assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToArray();
            Assert.DoesNotContain("PrecisionArena.ClientCore.Steam", references);
            Assert.DoesNotContain("PrecisionArena.ClientCore.Channel", references);
            Assert.DoesNotContain(references, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
            Assert.DoesNotContain(references, n => n.StartsWith("BouncyCastle", StringComparison.Ordinal));
        }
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
