using Godot;

namespace PrecisionArena.Client;

/// <summary>The full-screen purple radial gradient behind every screen. Never takes the mouse.</summary>
public partial class Backdrop : TextureRect
{
    public Backdrop()
    {
        Name = "Backdrop";
        MouseFilter = MouseFilterEnum.Ignore;
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.Scale;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Texture = new GradientTexture2D
        {
            Width = 256,
            Height = 144,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.4f),
            FillTo = new Vector2(1f, 0.4f),
            Gradient = new Gradient
            {
                Offsets = new[] { 0f, 1f },
                Colors = new[] { NeonPalette.BackdropCentre, NeonPalette.BackdropEdge },
            },
        };
    }
}
