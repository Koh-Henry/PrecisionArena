using System;

namespace PrecisionArena.ClientCore;

public static class TickMath
{
    public const long MicrosecondsPerSecond = 1_000_000;

    /// <summary>Floor division for a positive divisor (C# <c>/</c> truncates toward zero).</summary>
    public static long FloorDiv(long dividend, long divisor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(divisor);
        long quotient = dividend / divisor;
        return dividend % divisor < 0 ? quotient - 1 : quotient;
    }

    /// <summary><c>floor(elapsedUs × tickRate / 1_000_000)</c>; negative elapsed time gives a negative tick. Overflow throws.</summary>
    public static long ToTick(long elapsedUs, int tickRate) =>
        FloorDiv(checked(elapsedUs * tickRate), MicrosecondsPerSecond);
}
