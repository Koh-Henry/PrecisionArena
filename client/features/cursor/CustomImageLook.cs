using Godot;

namespace PrecisionArena.Client;

/// <summary>The player's own PNG, fitted into the cursor diameter. Appearance is not guaranteed at every size.</summary>
public sealed class CustomImageLook : ICursorLook
{
    public string Id => "custom";

    public string DisplayName => "Custom image";

    public CustomCursorImage? Source { get; set; }

    public bool HasImage => Source?.Texture is not null;

#if TOOLS
    internal event System.Action<CanvasItem, Texture2D>? TextureDrawn;
#endif

    public void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity)
    {
        if (Source?.Texture is not { } texture)
        {
            return;
        }

        Vector2 size = texture.GetSize();
        float scale = diameter / Mathf.Max(size.X, size.Y);
        Vector2 drawn = size * scale;
        canvas.DrawTextureRect(texture, new Rect2(centre - drawn / 2f, drawn), false, new Color(1f, 1f, 1f, opacity));
#if TOOLS
        TextureDrawn?.Invoke(canvas, texture);
#endif
    }
}
