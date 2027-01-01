using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using PrecisionArena.Tests;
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

        string root = TestRepository.FindRoot();
        foreach (string project in new[] { "client/PrecisionArena.Client.csproj", "client/PrecisionArena.Client.sln" })
        {
            Assert.DoesNotContain("DevTools", File.ReadAllText(Path.Combine(root, project)), StringComparison.Ordinal);
        }
    }

    // Recheck the .NET patch by hand when global.json moves.
    [Fact]
    public void Third_party_notices_name_the_pinned_versions()
    {
        string root = TestRepository.FindRoot();
        string Read(string path) => File.ReadAllText(Path.Combine(root, path));
        string[] notices = File.ReadAllLines(Path.Combine(root, "tools/playtest/THIRD-PARTY-NOTICES.txt"));
        using var pins = JsonDocument.Parse(Read("tools/godot-pins.json"));

        string godot = pins.RootElement.GetProperty("godotVersion").GetString()!;
        Assert.True(HasNotice(notices, "Godot Engine", godot, ": licence"), $"Expected Godot Engine {godot} in the summary and licence heading.");
        Assert.Contains($"Godot Engine {godot}: third-party components", notices);
        foreach (string project in new[] { "ClientCore.Channel", "ClientCore.Steam" })
        {
            var reference = XDocument.Parse(Read($"shared/{project}/PrecisionArena.{project}.csproj")).Descendants("PackageReference").Single();
            string name = reference.Attribute("Include")!.Value;
            string version = reference.Attribute("Version")!.Value.Trim('[', ']');
            Assert.True(HasNotice(notices, name, version), $"Expected {name} {version} in the summary and section heading.");
        }
    }

    [Theory]
    [InlineData("2.7.00", "2.7.0")]
    [InlineData("2.7.0", "2.7.00")]
    public void A_version_prefix_in_either_notice_location_is_insufficient(string summary, string heading)
    {
        const string name = "BouncyCastle.Cryptography";
        string[] notices = [$"  {name} {summary}   {name}.dll", $"{name} {heading}"];
        Assert.False(HasNotice(notices, name, "2.7.0"));
    }

    private static bool HasNotice(string[] lines, string name, string version, string headingSuffix = "")
    {
        string prefix = $"  {name} ";
        string? summary = lines.SingleOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return summary is not null
            && summary[prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() == version
            && lines.Contains($"{name} {version}{headingSuffix}", StringComparer.Ordinal);
    }
}
