using Godot;

namespace PrecisionArena.Client;

/// <summary>One selectable cursor appearance. Adding a look means one class plus one entry in <see cref="CursorLooks"/>.</summary>
public interface ICursorLook
{
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Draws centred at <paramref name="centre"/>; <paramref name="diameter"/> in the canvas's units;
    /// <paramref name="pixel"/> = canvas units per screen pixel (line widths are in screen pixels); opacity 0..1.</summary>
    void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity);
}
