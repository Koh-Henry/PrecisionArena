using Godot;

namespace PrecisionArena.Client;

/// <summary>A white ring with a dark outline and a small aim dot.</summary>
public sealed class CleanRingLook : ICursorLook
{
    private const int Segments = 64;

    public string Id => CursorLooks.DefaultId;

    public string DisplayName => "Clean ring";

    public void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity)
    {
        float outer = diameter / 2f;
        canvas.DrawArc(centre, outer - 2.5f * pixel, 0f, Mathf.Tau, Segments, new Color(0f, 0f, 0f, 0.75f * opacity), 5f * pixel, true);
        canvas.DrawArc(centre, outer - 1.5f * pixel, 0f, Mathf.Tau, Segments, new Color(1f, 1f, 1f, opacity), 3f * pixel, true);
        canvas.DrawCircle(centre, 2.5f * pixel, new Color(1f, 1f, 1f, opacity));
    }
}
