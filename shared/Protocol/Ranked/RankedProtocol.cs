namespace PrecisionArena.Protocol;

/// <summary>Wire constants for the ranked connection. DurationTicks and MaxSpeedQ8 mirror Simulation (a test pins them).</summary>
public static class RankedProtocol
{
    public const int Version = 2;
    public const string Path = "/ranked/v1";
    public const int MaxFrameBytes = 4096;
    public const int MaxDepth = 4;
    public const int MaxTicketHexLength = 2048;
    public const int ChannelTokenHexLength = 64;
    public const int DurationTicks = 7200;
    public const long MaxSpeedQ8 = 393_216;
    public const int MaxStartTick = 240;
    public const int LeaderboardPageSize = 25;
    public const int LeaderboardTopCount = 100;
}

public static class RankedErrorCodes
{
    public const string AuthFailed = "authFailed";
    public const string VersionMismatch = "versionMismatch";
    public const string Blocked = "blocked";
    public const string Busy = "busy";
    public const string Replaced = "replaced";
    public const string ProtocolViolation = "protocolViolation";
    public const string RateLimited = "rateLimited";
    public const string ServerShutdown = "serverShutdown";
    public const string InternalError = "internalError";

    public static bool IsKnown(string? code) => code is AuthFailed or VersionMismatch or Blocked or Busy
        or Replaced or ProtocolViolation or RateLimited or ServerShutdown or InternalError;
}

public static class RankedStopReasons
{
    public const string Restart = "restart";
    public const string Menu = "menu";
    public const string FocusLoss = "focusLoss";
    public const string DisplayChange = "displayChange";

    public static bool IsKnown(string? reason) => reason is Restart or Menu or FocusLoss or DisplayChange;
}

public static class RankedShotStatuses
{
    public const string Hit = "hit";
    public const string Miss = "miss";
    public const string Rejected = "rejected";

    public static bool IsKnown(string? status) => status is Hit or Miss or Rejected;
}

public static class RankedTerminals
{
    public const string Completed = "completed";
    public const string Aborted = "aborted";
}

public static class RankedLeaderboardKinds
{
    public const string Top = "top";
    public const string Friends = "friends";
}

public static class RankedBoardRefusals
{
    public const string Busy = "busy";
    public const string RateLimited = "rateLimited";
    public const string Unavailable = "unavailable";

    public static bool IsKnown(string? refusal) => refusal is Busy or RateLimited or Unavailable;
}
