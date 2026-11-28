namespace PrecisionArena.Ranked;

/// <summary>
/// Why the server rejected a shot before the simulation saw it (spec "Shots"). A shot the simulation rejects carries
/// the camelCase <c>RejectReason</c> name instead.
/// </summary>
public static class RankedRejectReasons
{
    public const string NotRunning = "notRunning";
    public const string WrongRound = "wrongRound";
    public const string SequenceNotIncreasing = "sequenceNotIncreasing";
    public const string Stale = "stale";
    public const string NotShown = "notShown";
    public const string Future = "future";
    public const string Late = "late";
    public const string AfterEnd = "afterEnd";
}
