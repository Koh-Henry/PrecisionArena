namespace PrecisionArena.Server;

/// <summary>Something the <see cref="RoundScheduler"/> drives about once a millisecond.</summary>
public interface ITickable
{
    void OnTick(long nowUs);
}
