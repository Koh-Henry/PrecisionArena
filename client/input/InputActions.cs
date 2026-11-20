using Godot;

namespace PrecisionArena.Client;

/// <summary>Registers the InputMap actions in code, so no hand-written serialized events live in project.godot.</summary>
public static class InputActions
{
    public const string Shoot = "shoot";
    public const string Restart = "restart";
    public const string Menu = "menu";
    public const string ToggleFullscreen = "toggle_fullscreen";

    public static void EnsureRegistered()
    {
        Add(Shoot, new InputEventMouseButton { ButtonIndex = MouseButton.Left });
        Add(Restart, new InputEventKey { PhysicalKeycode = Key.R });
        Add(Menu, new InputEventKey { PhysicalKeycode = Key.Escape });
        Add(ToggleFullscreen, new InputEventKey { PhysicalKeycode = Key.F11 });
    }

    private static void Add(string action, InputEvent binding)
    {
        if (InputMap.HasAction(action))
        {
            return;
        }

        InputMap.AddAction(action);
        InputMap.ActionAddEvent(action, binding);
    }
}
