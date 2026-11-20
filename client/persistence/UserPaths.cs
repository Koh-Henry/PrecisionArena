using Godot;

namespace PrecisionArena.Client;

/// <summary>The only place <c>user://</c> becomes an OS path for .NET I/O.</summary>
public static class UserPaths
{
    public static string DataDirectory() => ProjectSettings.GlobalizePath("user://");
}
