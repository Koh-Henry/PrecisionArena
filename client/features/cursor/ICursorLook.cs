using Godot;
using PrecisionArena.ClientCore;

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

internal static class CursorDrawing
{
    public static void DrawTrail(this ICursorLook look, CanvasItem canvas, CursorTrail trail, long nowUs, float diameter, float pixel)
    {
        for (int i = 0; i < trail.Count; i++)
        {
            TrailPoint point = trail[i];
            float fresh = 1f - Mathf.Clamp((nowUs - point.TimestampUs) / (float)CursorTrail.WindowUs, 0f, 1f);
            look.Draw(canvas, new Vector2(point.X, point.Y), diameter * (0.6f + 0.4f * fresh), pixel, 0.25f * fresh);
        }
    }
}
