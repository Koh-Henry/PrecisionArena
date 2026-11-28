namespace PrecisionArena.Ranked;

public static class RankedTicks
{
    public const int TickRate = 120;

    private const long MicrosPerSecond = 1_000_000;

    /// <summary>floor(us * 120 / 1_000_000), flooring toward negative infinity.</summary>
    public static int FromMicroseconds(long us)
    {
        long q = System.Math.DivRem(us * TickRate, MicrosPerSecond, out long r);
        return (int)(r < 0 ? q - 1 : q);
    }

    /// <summary>ceil(ticks * 1_000_000 / 120): the first microsecond at which <see cref="FromMicroseconds"/> reaches ticks.</summary>
    public static long ToMicroseconds(int ticks)
    {
        long n = ticks * MicrosPerSecond;
        long q = System.Math.DivRem(n, TickRate, out long r);
        return r > 0 ? q + 1 : q;
    }
}
