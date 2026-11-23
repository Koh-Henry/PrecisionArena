using Godot;

namespace PrecisionArena.Client;

/// <summary>The Neon Arcade colours, taken from the approved mockups.</summary>
public static class NeonPalette
{
    public static readonly Color Cyan = new("00E5FF");
    public static readonly Color Magenta = new("FF2FD6");

    /// <summary>Body text.</summary>
    public static readonly Color Text = new("F2E9FF");

    public static readonly Color Muted = new("A98FD0");
    public static readonly Color ButtonText = new("BDF6FF");

    /// <summary>Text on the cyan-to-magenta primary button.</summary>
    public static readonly Color PrimaryText = new("12001F");

    public static readonly Color Hit = new("6DFF9B");
    public static readonly Color Miss = new("FF4D6D");
    public static readonly Color Target = new("FF8C33");
    public static readonly Color BackdropCentre = new("1D0533");
    public static readonly Color BackdropEdge = new("07000D");
    public static readonly Color Arena = new("06000B");

    /// <summary>The practice strip, at 92% opacity.</summary>
    public static readonly Color Strip = new(0x14 / 255f, 0x00, 0x24 / 255f, 0.92f);
}
