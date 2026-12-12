using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Server;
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

        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.ClientCore");
        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.ClientCore.Channel");
        Assert.DoesNotContain(referenced, n => n.Contains("Test", StringComparison.Ordinal));
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Fact]
    public void Shared_and_client_projects_reference_no_server_project()
    {
        string root = RepositoryRoot();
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
    public async Task The_server_has_only_the_steam_verifier_and_one_that_fails_closed()
    {
        var verifiers = typeof(IIdentityVerifier).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIdentityVerifier).IsAssignableFrom(t))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal([typeof(SteamIdentityVerifier), typeof(UnavailableIdentityVerifier)], verifiers);
        var result = await new UnavailableIdentityVerifier().VerifyAsync(76561198000000001, new byte[] { 1, 2, 3 }, _ => { }, default);
        Assert.Equal(IdentityVerdict.Unavailable, result.Verdict);
        Assert.Null(result.Session);
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output");
    }
}
