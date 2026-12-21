using System;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>The writer serializes saves and probes. Sign-in and board reads run independently.</summary>
public interface IRoundStore
{
    Admission CheckIn(ulong steamId, DateTimeOffset now);

    /// <summary>Returns only after commit. Other than an unconfirmed commit, a failure means no save.</summary>
    /// <exception cref="SaveUnconfirmedException">Commit threw and rollback could not be confirmed.</exception>
    SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc);

    BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds);

    void Probe();
}

public sealed class SaveUnconfirmedException : Exception
{
    public SaveUnconfirmedException() : base("The ranked save could not be confirmed.") { }
}
