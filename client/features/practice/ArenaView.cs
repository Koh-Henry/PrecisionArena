using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>The arena in logical units (1920 × 1080, HUD band on top). Holds the one target view and the feedback layer.</summary>
public partial class ArenaView : Node2D
{
    private static readonly Color Background = new(0.06f, 0.07f, 0.09f);
    private static readonly Color HudBand = new(0.10f, 0.11f, 0.14f);
    private static readonly Color Border = new(0.25f, 0.27f, 0.32f);

    public TargetView Target { get; private set; } = null!;

    public FeedbackLayer Feedback { get; private set; } = null!;

    public override void _Ready()
    {
        Target = new TargetView();
        AddChild(Target);
        Feedback = new FeedbackLayer();
        AddChild(Feedback);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(0, 0, ArenaLayout.Width, ArenaLayout.Height), Background);
        DrawRect(new Rect2(0, 0, ArenaLayout.Width, ArenaLayout.HudHeight), HudBand);
        DrawRect(new Rect2(0, ArenaLayout.HudHeight, ArenaLayout.Width, ArenaLayout.Height - ArenaLayout.HudHeight), Border, false, 2);
    }
}
