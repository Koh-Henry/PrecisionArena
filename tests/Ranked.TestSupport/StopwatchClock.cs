using System.Diagnostics;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>A monotonic microsecond clock counting from its creation. Share one instance between the transport and the session client.</summary>
public sealed class StopwatchClock : ISessionClock
{
    private readonly long _origin = Stopwatch.GetTimestamp();

    // Elapsed since creation, so the multiplication cannot overflow however long the machine has been up.
    public long NowMicroseconds => (long)Stopwatch.GetElapsedTime(_origin).TotalMicroseconds;
}
