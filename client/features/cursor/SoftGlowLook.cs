using Godot;

namespace PrecisionArena.Client;

/// <summary>A soft radial glow with a bright rim and a small aim dot.</summary>
public sealed class SoftGlowLook : ICursorLook
{
    private GradientTexture2D? _texture;

    public string Id => "glow";

    public string DisplayName => "Soft glow";

    public void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity)
    {
        _texture ??= BuildTexture();
        canvas.DrawTextureRect(_texture, new Rect2(centre - new Vector2(diameter, diameter) / 2f, new Vector2(diameter, diameter)), false, new Color(1f, 1f, 1f, opacity));
        canvas.DrawCircle(centre, 2.5f * pixel, new Color(1f, 1f, 1f, opacity));
    }

    private static GradientTexture2D BuildTexture()
    {
        Gradient gradient = new()
        {
            Offsets = new[] { 0f, 0.72f, 0.88f, 1f },
            Colors = new[]
            {
                new Color(1f, 1f, 1f, 0.10f),
                new Color(1f, 0.925f, 0.98f, 0.28f),
                new Color(1f, 1f, 1f, 0.95f),
                new Color(1f, 0.78f, 0.94f, 0f),
            },
        };
        return new GradientTexture2D
        {
            Gradient = gradient,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f),
            FillTo = new Vector2(1f, 0.5f),
            Width = 128,
            Height = 128,
        };
    }
}
