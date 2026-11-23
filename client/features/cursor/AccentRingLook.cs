using Godot;

namespace PrecisionArena.Client;

/// <summary>A cyan ring with two translucent halos and a cyan aim dot.</summary>
public sealed class AccentRingLook : ICursorLook
{
    private const int Segments = 64;
    private static readonly Color Accent = new(0x40 / 255f, 0xE0 / 255f, 1f);

    public string Id => "accent";

    public string DisplayName => "Accent ring";

    public void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity)
    {
        float outer = diameter / 2f;
        canvas.DrawArc(centre, outer - 4.5f * pixel, 0f, Mathf.Tau, Segments, Accent with { A = 0.15f * opacity }, 9f * pixel, true);
        canvas.DrawArc(centre, outer - 3f * pixel, 0f, Mathf.Tau, Segments, Accent with { A = 0.25f * opacity }, 6f * pixel, true);
        canvas.DrawArc(centre, outer - 1.5f * pixel, 0f, Mathf.Tau, Segments, Accent with { A = opacity }, 3f * pixel, true);
        canvas.DrawCircle(centre, 2.5f * pixel, Accent with { A = opacity });
    }
}
