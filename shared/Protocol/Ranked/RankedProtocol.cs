namespace PrecisionArena.Protocol;

/// <summary>Wire constants for the ranked connection. DurationTicks and MaxSpeedQ8 mirror Simulation (a test pins them).</summary>
public static class RankedProtocol
{
    public const int Version = 3;
    public const string Path = "/ranked/v1";
    public const int MaxFrameBytes = 4096;
    public const int MaxDepth = 4;
    public const int MaxTicketHexLength = 2048;
    public const int ChannelTokenHexLength = 64;
    public const int MaxFriendIdsPerPart = 125;
    public const int MaxFriendIds = 2 * MaxFriendIdsPerPart;
    public const int LeaderboardPageSize = 20;
    public const int MaxTopEntries = 100;
    public const string AchievedUtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    public const int DurationTicks = 7200;
    public const long MaxSpeedQ8 = 393_216;
    public const int MaxStartTick = 240;
}

public static class RankedLeaderboardKinds
{
    public const string Top = "top";
    public const string Friends = "friends";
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
    public const string SaveFailed = "saveFailed";
    public const string SaveUnconfirmed = "saveUnconfirmed";

    public static bool IsKnown(string? code) => code is AuthFailed or VersionMismatch or Blocked or Busy
        or Replaced or ProtocolViolation or RateLimited or ServerShutdown or InternalError or SaveFailed or SaveUnconfirmed;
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
