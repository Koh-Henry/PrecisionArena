using Godot;

namespace PrecisionArena.Client;

/// <summary>Has a script path that the fixture PCK holds with this exact case.</summary>
[ScriptPath("res://app/Main.cs")]
public sealed class Main
{
    /// <summary>A literal the fixture PCK holds as <c>main.tscn.remap</c>.</summary>
    public static string Scene() => "res://app/main.tscn";

    /// <summary>Wrong case: the fixture PCK holds <c>res://app/main.tscn.remap</c>.</summary>
    public static string WrongCase() => "res://App/main.tscn";
}

/// <summary>A development-harness type name the release rules deny.</summary>
public sealed class SmokeTest
{
}
