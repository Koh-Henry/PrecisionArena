using System;
using System.IO;
using System.Linq;
using System.Reflection;
using PrecisionArena.ClientCore;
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
    public void The_game_does_not_reference_the_steam_project_yet()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        string project = File.ReadAllText(Path.Combine(dir!.FullName, "client", "PrecisionArena.Client.csproj"));

        Assert.DoesNotContain("ClientCore.Steam", project, StringComparison.Ordinal);
    }
}
