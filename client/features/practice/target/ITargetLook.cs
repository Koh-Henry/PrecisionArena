using Godot;

namespace PrecisionArena.Client;

/// <summary>How a target is drawn. A look is visual only: the hit area is always the rule radius.</summary>
public interface ITargetLook
{
    string Id { get; }

    string DisplayName { get; }

    /// <summary>Draws the target on <paramref name="canvas"/> (during its draw pass) at <paramref name="centre"/>; <paramref name="pixel"/> scales line widths.</summary>
    void Draw(CanvasItem canvas, Vector2 centre, float radius, float pixel);
}
