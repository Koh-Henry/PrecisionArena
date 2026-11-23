using Godot;

namespace PrecisionArena.Client;

/// <summary>The cyan to magenta title: a canvas_item shader on a Label plus a glow-only label behind it.
/// In a Label's shader <c>UV</c> addresses the font atlas, so the horizontal position comes from <c>VERTEX.x</c> and the label's width.</summary>
public static class TitleGradient
{
    // In fragment() COLOR already holds the vertex colour times the TEXTURE sample, so COLOR.a is the glyph coverage and is used once. The title label has no shadow or outline (TitleGradientLabel); the glow is the separate TitleGlow label behind it.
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
    COLOR = vec4(mix(cyan.rgb, magenta.rgb, t), COLOR.a);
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

    /// <summary>A <see cref="NeonTheme.TitleGradientLabel"/> that shrinks to its text and fills it with the gradient, with the magenta glow drawn by a transparent-fill copy behind it.</summary>
    public static Label Create(string text)
    {
        Label title = Ui.Text(text, NeonTheme.TitleGradientLabel);
        title.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;
        title.Material = Material();
        Label glow = Ui.Text(text, NeonTheme.TitleGlow);
        glow.ShowBehindParent = true;
        glow.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        title.AddChild(glow);
        title.Resized += () => Material().SetShaderParameter("label_width", title.Size.X);
        return title;
    }
}
