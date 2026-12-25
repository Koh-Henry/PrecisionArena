using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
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

    // Matches the section titles, which start a line, not the indented summary. Recheck the .NET patch by hand when global.json moves.
    [Fact]
    public void Third_party_notices_name_the_pinned_versions()
    {
        string root = RepoRoot();
        string Read(string path) => File.ReadAllText(Path.Combine(root, path));
        string notices = Read("tools/playtest/THIRD-PARTY-NOTICES.txt");
        using var pins = JsonDocument.Parse(Read("tools/godot-pins.json"));

        Assert.Contains("\nGodot Engine " + pins.RootElement.GetProperty("godotVersion").GetString(), notices, StringComparison.Ordinal);
        foreach (string project in new[] { "ClientCore.Channel", "ClientCore.Steam" })
        {
            var reference = XDocument.Parse(Read($"shared/{project}/PrecisionArena.{project}.csproj")).Descendants("PackageReference").Single();
            string version = reference.Attribute("Version")!.Value.Trim('[', ']');
            Assert.Contains($"\n{reference.Attribute("Include")!.Value} {version}", notices, StringComparison.Ordinal);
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
