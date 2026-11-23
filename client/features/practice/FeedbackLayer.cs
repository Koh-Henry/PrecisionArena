using System.Collections.Generic;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>A neutral ring at click time, recoloured when the outcome arrives; it grows (0.8 units per 60 Hz frame) while it fades. Bounded and short-lived; never affects scoring.</summary>
public partial class FeedbackLayer : Node2D
{
    private const int MaxMarkers = 32;
    private const double LifetimeSeconds = 0.35;
    private static readonly Color Pending = Colors.White;
    private const float FramesPerSecond = 60f;
    private static readonly Color HitColor = NeonPalette.Hit;
    private static readonly Color MissColor = NeonPalette.Miss;
    private static readonly Color RejectedColor = NeonPalette.Muted;
    private readonly List<Marker> _markers = new();

    public int Count => _markers.Count;

    public void Flash(int sequence, int x, int y)
    {
        if (_markers.Count >= MaxMarkers)
        {
            _markers.RemoveAt(0);
        }

        _markers.Add(new Marker { Sequence = sequence, Position = new Vector2(x / ArenaLayout.SubunitsPerUnit, y / ArenaLayout.SubunitsPerUnit), Color = Pending });
        QueueRedraw();
    }

    public void Resolve(int sequence, string status)
    {
        foreach (Marker marker in _markers)
        {
            if (marker.Sequence == sequence)
            {
                marker.Color = status == ShotStatuses.Hit ? HitColor : status == ShotStatuses.Miss ? MissColor : RejectedColor;
                marker.Age = 0;
            }
        }

        QueueRedraw();
    }

    public void Clear()
    {
        _markers.Clear();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_markers.Count == 0)
        {
            return;
        }

        foreach (Marker marker in _markers)
        {
            marker.Age += delta;
        }

        _markers.RemoveAll(static m => m.Age > LifetimeSeconds);
        QueueRedraw();
    }

    public override void _Draw()
    {
        foreach (Marker marker in _markers)
        {
            float alpha = 1f - (float)(marker.Age / LifetimeSeconds);
            float radius = 10f + 0.8f * (float)(marker.Age * FramesPerSecond);
            DrawArc(marker.Position, radius, 0, Mathf.Tau, 24, new Color(marker.Color, alpha), 2);
        }
    }

    private sealed class Marker
    {
        public int Sequence { get; init; }

        public Vector2 Position { get; init; }

        public Color Color { get; set; }

        public double Age { get; set; }
    }
}
