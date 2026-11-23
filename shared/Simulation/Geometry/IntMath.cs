namespace PrecisionArena.Simulation;

public static class IntMath
{
    /// <summary>Divides and rounds half away from zero. The denominator must be positive.</summary>
    public static long RoundDiv(long numerator, long denominator)
    {
        long half = denominator / 2;
        return numerator >= 0 ? (numerator + half) / denominator : -((-numerator + half) / denominator);
    }

    /// <summary>The smallest r with r*r at least value, for value in [0, 4e18).</summary>
    public static long CeilSqrt(long value)
    {
        if (value <= 1)
        {
            return value < 0 ? 0 : value;
        }

        long r = value;
        long next = (r + 1) / 2;
        while (next < r)
        {
            r = next;
            next = (r + value / r) / 2;
        }

        return r * r >= value ? r : r + 1;
    }
}
