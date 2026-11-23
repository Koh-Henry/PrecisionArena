using Godot;

namespace PrecisionArena.Client;

/// <summary>The cyan to magenta title: a canvas_item shader on a Label plus a glow-only label behind it.
/// In a Label's shader <c>UV</c> addresses the font atlas, so the horizontal position comes from <c>VERTEX.x</c> and the label's width.</summary>
public static class TitleGradient
{
    // Godot also runs the material for the shadow glyphs (their colour alpha is below 1), which are dropped here: the glow is the separate label behind.
    private const string Code = @"shader_type canvas_item;

uniform vec4 cyan : source_color = vec4(0.0, 0.898, 1.0, 1.0);
uniform vec4 magenta : source_color = vec4(1.0, 0.184, 0.839, 1.0);
uniform float label_width = 1.0;

varying float local_x;

void vertex() {
    local_x = VERTEX.x;
}

void fragment() {
    float t = clamp(local_x / max(label_width, 1.0), 0.0, 1.0);
    vec4 glyph = texture(TEXTURE, UV);
    float fill = step(0.99, COLOR.a);
    COLOR = vec4(mix(cyan.rgb, magenta.rgb, t), glyph.a * COLOR.a * fill);
}";

    private static ShaderMaterial? _material;

    /// <summary>The one shared gradient material. Its width uniform follows the label made by <see cref="Create"/>, so use it on a single title.</summary>
    public static ShaderMaterial Material()
    {
        if (_material is null)
        {
            _material = new ShaderMaterial { Shader = new Shader { Code = Code } };
            _material.SetShaderParameter("cyan", NeonPalette.Cyan);
            _material.SetShaderParameter("magenta", NeonPalette.Magenta);
        }

        return _material;
    }

    /// <summary>A <see cref="NeonTheme.TitleLabel"/> that shrinks to its text and fills it with the gradient, with the magenta glow drawn by a transparent copy behind it.</summary>
    public static Label Create(string text)
    {
        Label title = Ui.Text(text, NeonTheme.TitleLabel);
        title.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;
        title.Material = Material();
        Label glow = Ui.Text(text, NeonTheme.TitleLabel);
        glow.ShowBehindParent = true;
        glow.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        glow.AddThemeColorOverride("font_color", Colors.Transparent);  // only the theme's magenta shadow shows
        title.AddChild(glow);
        title.Resized += () => Material().SetShaderParameter("label_width", title.Size.X);
        return title;
    }
}
