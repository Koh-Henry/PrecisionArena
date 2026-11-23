namespace PrecisionArena.Simulation;

public static class IntMath
{
    /// <summary>Divides and rounds half away from zero. The denominator must be positive.</summary>
    public static long RoundDiv(long numerator, long denominator)
    {
        long half = denominator / 2;
        return numerator >= 0 ? (numerator + half) / denominator : -((-numerator + half) / denominator);
    }
}
