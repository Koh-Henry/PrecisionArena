using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>Where finished ranked rounds go.</summary>
public interface IRoundStore
{
    void Save(RankedRoundRecord record);
}
