using System;

namespace PrecisionArena.ClientCore;

/// <summary>The game-drawn cursor: raw device counts times sensitivity move it inside the arena rectangle.</summary>
public sealed class VirtualCursor
{
    public const double MaxX = ArenaLayout.Width - 1.0 / 256;
    public const double MaxY = ArenaLayout.Height - 1.0 / 256;
    private const double CentreX = 960;
    private const double CentreY = 588;
    private readonly double _sensitivity;

    public VirtualCursor(int sensitivityHundredths) => _sensitivity = sensitivityHundredths / 100.0;

    public double X { get; private set; } = CentreX;

    public double Y { get; private set; } = CentreY;

    /// <summary>Starts at a pointer position in arena units, or at the centre when it is not inside the arena.</summary>
    public void StartAt(double localX, double localY)
    {
        bool inside = double.IsFinite(localX) && double.IsFinite(localY)
            && localX >= 0 && localX < ArenaLayout.Width && localY >= 0 && localY < ArenaLayout.Height;
        if (inside)
        {
            Place(localX, localY);
            return;
        }

        X = CentreX;
        Y = CentreY;
    }

    public void Move(double deviceDx, double deviceDy)
    {
        if (!double.IsFinite(deviceDx) || !double.IsFinite(deviceDy))
        {
            return;
        }

        X = Math.Clamp(X + deviceDx * _sensitivity, 0, MaxX);
        Y = Math.Clamp(Y + deviceDy * _sensitivity, 0, MaxY);
    }

    /// <summary>Puts the cursor at a position in arena units, clamped to the arena. Non-finite values are ignored.</summary>
    public void Place(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return;
        }

        X = Math.Clamp(x, 0, MaxX);
        Y = Math.Clamp(y, 0, MaxY);
    }
}
