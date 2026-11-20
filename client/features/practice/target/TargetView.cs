using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Draws the active target at its snapshot position and mathematical radius. No physics, no hit logic.</summary>
public partial class TargetView : Node2D
{
    private static readonly Color Fill = new(0.95f, 0.55f, 0.20f);
    private float _radius;

    public int? TargetId { get; private set; }

    public void Apply(VisibleTargetDto? target)
    {
        if (target is null)
        {
            Visible = false;
            TargetId = null;
            return;
        }

        Visible = true;
        TargetId = target.Id;
        Position = new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit);
        float radius = target.Radius / ArenaLayout.SubunitsPerUnit;
        if (radius != _radius)
        {
            _radius = radius;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        DrawCircle(Vector2.Zero, _radius, Fill);
        DrawArc(Vector2.Zero, _radius, 0, Mathf.Tau, 64, Colors.White, 2);
    }
}
