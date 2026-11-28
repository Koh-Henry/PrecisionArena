namespace PrecisionArena.Ranked;

public enum RankedPhase { Countdown, Running, Ending, Completed, Aborted }

public enum RankedAbortReason
{
    Restart,
    Menu,
    FocusLoss,
    DisplayChange,
    ConnectionLost,
    Replaced,
    ProtocolViolation,
    ServerShutdown,
    SteamInvalid,
}
