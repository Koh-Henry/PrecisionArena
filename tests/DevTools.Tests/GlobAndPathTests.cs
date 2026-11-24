using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class GlobAndPathTests
{
    [Theory]
    [InlineData("*.pdb", "a.pdb", true)]
    [InlineData("*.pdb", "dir/a.pdb", false)]
    [InlineData("**/*.pdb", "a.pdb", true)]
    [InlineData("**/*.pdb", "data_x/sub/a.pdb", true)]
    [InlineData("**/*.PDB", "data_x/A.pdb", true)]
    [InlineData("data_*/PrecisionArena.*.dll", "data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll", true)]
    [InlineData("data_*/PrecisionArena.*.dll", "data_x/sub/PrecisionArena.Client.dll", false)]
    [InlineData("res://diagnostics/**", "res://diagnostics/smoke_test.tscn", true)]
    [InlineData("res://diagnostics/**", "res://app/diagnostics/x", false)]
    [InlineData("**/export_credentials.cfg", "res://export_credentials.cfg", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "a/c", false)]
    [InlineData("xunit*", "xunit.core", true)]
    [InlineData("*.Tests", "PrecisionArena.Simulation.Tests", true)]
    [InlineData("a+b(c)", "a+b(c)", true)]
    [InlineData("**", "any/depth/at/all", true)]
    public void Glob_operators_and_case(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new Glob(pattern).IsMatch(path));

    [Theory]
    [InlineData("res://diagnostics/**", "res://diagnostics/a\nb", true)]
    [InlineData("**", "a\nb/c", true)]
    [InlineData("*.pdb", "a.pdb\n", false)]
    [InlineData("**/*.pdb", "x/a.pdb\r\n", false)]
    [InlineData("a?c", "a\nc", true)]
    public void Glob_treats_newlines_as_ordinary_characters(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new Glob(pattern).IsMatch(path));

    [Fact]
    public void Glob_handles_long_hostile_paths_in_linear_time()
    {
        string path = new string('a', 4_096) + "!";
        Assert.False(new Glob("**/*a*a*a*a*.pdb").IsMatch(path));
    }

    [Theory]
    [InlineData("app/Main.cs", true)]
    [InlineData(".godot/uid_cache.bin", true)]
    [InlineData("", false)]
    [InlineData("../escape", false)]
    [InlineData("a/../b", false)]
    [InlineData("./a", false)]
    [InlineData("a//b", false)]
    [InlineData("/rooted", false)]
    [InlineData("C:/drive", false)]
    [InlineData("a\\b", false)]
    [InlineData("nul\0", false)]
    [InlineData("a\nb", false)]
    [InlineData("a\tb", false)]
    [InlineData("a\u007fb", false)]
    public void Safe_relative_paths(string path, bool expected) =>
        Assert.Equal(expected, ExportPaths.IsSafeRelative(path));

    [Theory]
    [InlineData("app/Main.cs", "res://app/Main.cs")]
    [InlineData("res://app/Main.cs", "res://app/Main.cs")]
    [InlineData("../outside", null)]
    [InlineData("res://../outside", null)]
    public void Pck_paths_become_res_paths_unless_they_escape(string stored, string? expected) =>
        Assert.Equal(expected, ExportPaths.ToResPath(stored));
}
