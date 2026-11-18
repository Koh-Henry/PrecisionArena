using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public static class CoordinateMapper
{
    /// <summary>Viewport event → arena-local logical units (MakeInputLocal applies the canvas transform) → quantized subunits.</summary>
    public static bool TryMap(CanvasItem arena, InputEventMouse @event, out int x, out int y)
    {
        var local = (InputEventMouse)arena.MakeInputLocal(@event);
        return ArenaQuantizer.TryQuantize(local.Position.X, local.Position.Y, out x, out y);
    }
}
