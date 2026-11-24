using System;
using Godot;

namespace PrecisionArena.Client;

/// <summary>Small builders so screens can be assembled in code without per-screen .tscn layouts.</summary>
public static class Ui
{
    /// <summary>A centred label that ignores the mouse and takes its look from a Neon type variation (empty for the plain Label style).</summary>
    public static Label Text(string text, string variation = "") =>
        new() { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center, ThemeTypeVariation = variation };

    /// <summary>The gradient call-to-action button.</summary>
    public static Button Primary(string text, Action pressed)
    {
        Button button = Button(text, pressed);
        button.ThemeTypeVariation = NeonTheme.PrimaryButton;
        return button;
    }

    public static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(220, 56) };
        button.Pressed += pressed;
        return button;
    }

    public static Button Toggle(string text, ButtonGroup group, Action pressed)
    {
        Button button = Button(text, pressed);
        button.ToggleMode = true;
        button.ButtonGroup = group;
        return button;
    }

    /// <summary>Global centre of a control, in viewport coordinates.</summary>
    public static Vector2 Centre(Control control) => control.GetGlobalRect().GetCenter();
}
