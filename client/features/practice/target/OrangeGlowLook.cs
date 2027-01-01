using Godot;

namespace PrecisionArena.Client;

/// <summary>Orange disc with a white outline and a soft glow outside the rule radius.</summary>
public sealed class OrangeGlowLook : ITargetLook
{
    private static readonly (float Scale, float Alpha)[] Glow = { (1.45f, 0.06f), (1.30f, 0.10f), (1.15f, 0.16f) };

    public string Id => "orange";

    public string DisplayName => "Orange glow";

    public void Draw(CanvasItem canvas, Vector2 centre, float radius, float pixel)
    {
        foreach (var (scale, alpha) in Glow)
        {
            canvas.DrawCircle(centre, radius * scale, new Color(NeonPalette.Target, alpha));
        }

        canvas.DrawCircle(centre, radius, NeonPalette.Target);
        canvas.DrawArc(centre, radius, 0, Mathf.Tau, 64, Colors.White, 2f * pixel, true);
    }
}
