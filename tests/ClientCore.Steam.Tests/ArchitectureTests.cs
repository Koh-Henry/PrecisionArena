using System;
using System.IO;
using System.Linq;
using System.Reflection;
using PrecisionArena.ClientCore;
using PrecisionArena.Tests;
using Xunit;

namespace PrecisionArena.ClientCore.Steam.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Only_ClientCore_Steam_references_steamworks()
    {
        Assembly[] others =
        [
            typeof(ISteamIdentity).Assembly,
            typeof(PrecisionArena.Protocol.ProtocolVersion).Assembly,
            typeof(PrecisionArena.Simulation.CircleHitTest).Assembly,
            typeof(PrecisionArena.Ranked.RankedBoard).Assembly,
        ];

        foreach (Assembly assembly in others)
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), n => (n.Name ?? string.Empty).StartsWith("Steamworks", StringComparison.Ordinal));
        }

        Assert.Contains(typeof(SteamworksIdentity).Assembly.GetReferencedAssemblies(), n => n.Name == "Steamworks.NET");
    }

    [Fact]
    public void The_game_references_ranked_adapters_without_a_direct_Steamworks_dependency()
    {
        string project = File.ReadAllText(Path.Combine(TestRepository.FindRoot(), "client", "PrecisionArena.Client.csproj"));

        Assert.Contains("PrecisionArena.ClientCore.Steam.csproj", project);
        Assert.Contains("PrecisionArena.ClientCore.Channel.csproj", project);
        Assert.DoesNotContain("Steamworks.NET", project);
    }
}
