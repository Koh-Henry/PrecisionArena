using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Godot's monotonic microsecond clock behind the engine-free interface.</summary>
public sealed class MonotonicSessionClock : ISessionClock
{
    public long NowMicroseconds => (long)Time.GetTicksUsec();
}
