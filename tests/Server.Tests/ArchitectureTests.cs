using System;
using System.IO;
using System.Linq;
using PrecisionArena.Server;
using PrecisionArena.Tests;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class ArchitectureTests
{
    [Fact]
    public void Server_references_neither_ClientCore_nor_test_assemblies()
    {
        var referenced = typeof(RoundScheduler).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referenced, IsClientCore);
        Assert.DoesNotContain(referenced, n => n.Contains("Test", StringComparison.Ordinal));
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("PrecisionArena.ClientCore", true)]
    [InlineData("PrecisionArena.ClientCore.Channel", true)]
    [InlineData("PrecisionArena.ClientCore.Steam", true)]
    [InlineData("precisionarena.clientcore.steam", true)]
    [InlineData("PrecisionArena.ClientCore.Another.Adapter", true)]
    [InlineData("PrecisionArena.ClientCoreTools", false)]
    [InlineData("Vendor.PrecisionArena.ClientCore", false)]
    [InlineData("PrecisionArena.Protocol", false)]
    public void ClientCore_includes_only_the_root_and_its_adapters(string name, bool forbidden) =>
        Assert.Equal(forbidden, IsClientCore(name));

    private static bool IsClientCore(string name)
    {
        const string root = "PrecisionArena.ClientCore";
        return name.Equals(root, StringComparison.OrdinalIgnoreCase) || name.StartsWith(root + ".", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Shared_and_client_projects_reference_no_server_project()
    {
        string root = TestRepository.FindRoot();
        var projects = new[] { "shared", "client" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "*.csproj", SearchOption.AllDirectories))
            .ToList();

        Assert.NotEmpty(projects);
        Assert.All(projects, path =>
        {
            string text = File.ReadAllText(path);
            Assert.False(text.Contains("server/", StringComparison.OrdinalIgnoreCase)
                || text.Contains("server\\", StringComparison.OrdinalIgnoreCase), $"{path} references a server project");
        });
    }

    [Fact]
    public void The_only_identity_verifier_in_the_server_is_steams()
    {
        var verifiers = typeof(IIdentityVerifier).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIdentityVerifier).IsAssignableFrom(t))
            .ToList();
        Assert.Equal([typeof(SteamIdentityVerifier)], verifiers);
    }
}
