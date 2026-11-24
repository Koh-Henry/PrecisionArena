using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Draws the active target at its snapshot position and mathematical radius. No physics, no hit logic.</summary>
public partial class TargetView : Node2D
{
    private float _radius;

    /// <summary>Resolved once; the target is drawn through it.</summary>
    public ITargetLook Look { get; } = TargetLooks.Resolve(TargetLooks.DefaultId);

    /// <summary>How many times the target has been drawn (a smoke-test hook).</summary>
    public int DrawCount { get; private set; }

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
        DrawCount++;
        Look.Draw(this, Vector2.Zero, _radius, 1f);
    }
}
