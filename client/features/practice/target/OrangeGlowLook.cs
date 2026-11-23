using Godot;

namespace PrecisionArena.Client;

/// <summary>Orange disc with a white outline and a soft glow of four faint rings outside the rule radius.</summary>
public sealed class OrangeGlowLook : ITargetLook
{
    private static readonly float[] GlowScale = { 1.45f, 1.30f, 1.15f, 1.00f };
    private static readonly float[] GlowAlpha = { 0.06f, 0.10f, 0.16f, 0.25f };

    public string Id => "orange";

    public string DisplayName => "Orange glow";

    public void Draw(CanvasItem canvas, Vector2 centre, float radius, float pixel)
    {
        for (int i = 0; i < GlowScale.Length; i++)
        {
            canvas.DrawCircle(centre, radius * GlowScale[i], new Color(NeonPalette.Target, GlowAlpha[i]));
        }

        canvas.DrawCircle(centre, radius, NeonPalette.Target);
        canvas.DrawArc(centre, radius, 0, Mathf.Tau, 64, Colors.White, 2f * pixel, true);
    }
}
