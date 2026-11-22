using System;

namespace Godot;

/// <summary>Same shape as GodotSharp's attribute, which Godot's source generators put on every script class.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ScriptPathAttribute(string path) : Attribute
{
    public string Path { get; } = path;
}
