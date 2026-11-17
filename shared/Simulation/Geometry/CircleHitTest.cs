namespace PrecisionArena.Simulation;

public static class CircleHitTest
{
    /// <summary>True when p lies inside or exactly on the circle. radius is in logical units.</summary>
    public static bool Contains(LogicalPoint center, int radius, LogicalPoint p)
    {
        long dx = (long)p.X - center.X;
        long dy = (long)p.Y - center.Y;
        long r = (long)radius * ArenaConstants.SubunitsPerUnit;
        if (dx > r || dx < -r || dy > r || dy < -r)
        {
            return false; // also keeps dx*dx from overflowing long for extreme int coordinates
        }

        return dx * dx + dy * dy <= r * r;
    }
}
