namespace PrecisionArena.Simulation;

public static class TargetBounds
{
    /// <summary>Inclusive range of legal target centres, in subunits, for a radius in logical units.</summary>
    public static (int MinCx, int MaxCx, int MinCy, int MaxCy) For(int radius)
    {
        int unit = ArenaConstants.SubunitsPerUnit;
        return (
            (radius + ArenaConstants.Padding) * unit,
            (ArenaConstants.Width - radius - ArenaConstants.Padding) * unit,
            (ArenaConstants.HudHeight + radius + ArenaConstants.Padding) * unit,
            (ArenaConstants.Height - radius - ArenaConstants.Padding) * unit);
    }
}
