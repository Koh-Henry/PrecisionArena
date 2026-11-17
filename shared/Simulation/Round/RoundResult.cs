namespace PrecisionArena.Simulation;

public sealed record RoundResult(
    RoundState Terminal,
    AbortReason? AbortReason,
    int TerminalTick,
    int Hits,
    int Misses,
    int Expired,
    int Rejected,
    int Score,
    int AccuracyBasisPoints,
    int? MedianAcquisitionTicks,
    long? MeanAcquisitionTicksX1000);
