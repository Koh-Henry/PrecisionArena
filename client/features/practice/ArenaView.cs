using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>The arena in logical units (1920 × 1080; the HUD strip covers the top band). Holds the one target view and the feedback layer.</summary>
public partial class ArenaView : Node2D
{
    private const int GridStep = 77;
    private static readonly Color GridLine = new(NeonPalette.Cyan, 0.06f);

    public TargetView Target { get; private set; } = null!;

    public FeedbackLayer Feedback { get; private set; } = null!;

    public override void _Ready()
    {
        Target = new TargetView();
        AddChild(Target);
        Feedback = new FeedbackLayer();
        AddChild(Feedback);
    }

    /// <summary>Drawn once: the arena fill and the grid. Nothing here changes during a round, so it is never redrawn.</summary>
    public override void _Draw()
    {
        DrawRect(new Rect2(0, 0, ArenaLayout.Width, ArenaLayout.Height), NeonPalette.Arena);
        for (int x = 0; x <= ArenaLayout.Width; x += GridStep)
        {
            DrawLine(new Vector2(x, 0), new Vector2(x, ArenaLayout.Height), GridLine, 1);
        }

        for (int y = 0; y <= ArenaLayout.Height; y += GridStep)
        {
            DrawLine(new Vector2(0, y), new Vector2(ArenaLayout.Width, y), GridLine, 1);
        }
    }
}
