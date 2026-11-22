using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class AssemblyInspectorTests
{
    private static string InBin(string file) => Path.Combine(AppContext.BaseDirectory, file);

    [Fact]
    public void Reads_name_references_and_types_of_a_real_engine_free_assembly()
    {
        AssemblyFacts facts = AssemblyInspector.Inspect(InBin("PrecisionArena.ClientCore.dll"));

        Assert.Equal("PrecisionArena.ClientCore", facts.Name);
        Assert.Contains("PrecisionArena.Simulation", facts.References);
        Assert.Contains("PrecisionArena.Protocol", facts.References);
        Assert.DoesNotContain(facts.References, r => r.StartsWith("GodotSharp", StringComparison.Ordinal));
        Assert.Contains("PrecisionArena.ClientCore.LocalPracticeSession", facts.TypeNames);
    }

    [Fact]
    public void Reads_script_paths_and_res_literals_of_the_fixture_client()
    {
        AssemblyFacts facts = AssemblyInspector.Inspect(InBin("PrecisionArena.Client.dll"));

        Assert.Equal("PrecisionArena.Client", facts.Name);
        Assert.Contains("GodotSharp", facts.References);
        Assert.Contains("PrecisionArena.Client.SmokeTest", facts.TypeNames);
        Assert.Equal(new[] { "res://App/main.tscn", "res://app/Main.cs", "res://app/main.tscn" }, facts.ResourcePaths);
        Assert.False(facts.OptimizationsDisabled);
    }

    [Fact]
    public void Optimization_flag_matches_the_runtime_view()
    {
        bool expected = typeof(AssemblyInspectorTests).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled ?? false;
        Assert.Equal(expected, AssemblyInspector.Inspect(typeof(AssemblyInspectorTests).Assembly.Location).OptimizationsDisabled);
        Assert.False(AssemblyInspector.Inspect(typeof(System.Text.Json.JsonSerializer).Assembly.Location).OptimizationsDisabled);
    }

    [Fact]
    public void Garbage_and_native_images_are_rejected_without_loading()
    {
        using var dir = new TempDir();
        Assert.Throws<BadImageFormatException>(() => AssemblyInspector.Inspect(dir.File("garbage.dll", "not a PE file at all")));
        Assert.Throws<InvalidDataException>(() => AssemblyInspector.Inspect(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));
    }
}
