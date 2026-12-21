using System;
using System.Globalization;

namespace PrecisionArena.Protocol;

/// <summary>
/// Trust-boundary checks for ranked messages. Each Validate returns null when the message is OK,
/// otherwise the first failing rule. None of them throw.
/// </summary>
public static class RankedPayloadLimits
{
    /// <summary>The largest round-trip time, in milliseconds, a <c>ping</c> reports.</summary>
    public const int MaxRttMs = 60_000;

    private const string NullPayload = "null payload";
    private const long StateMinX = PayloadLimits.MinX * 256L;
    private const long StateMaxXExclusive = PayloadLimits.MaxXExclusive * 256L;
    private const long StateMinY = PayloadLimits.MinY * 256L;
    private const long StateMaxYExclusive = PayloadLimits.MaxYExclusive * 256L;

    public static string? Validate(RankedClientMessage? message) => message switch
    {
        null => NullPayload,
        HelloMessage m => Range("ProtocolVersion", m.ProtocolVersion, 0, int.MaxValue)
            ?? Ascii("BuildId", m.BuildId, 1, PayloadLimits.MaxStringLength)
            ?? Ascii("ProtectionStatus", m.ProtectionStatus, 1, PayloadLimits.MaxInputCategoryLength)
            ?? (m.SteamId == 0 ? "SteamId out of range" : null)
            ?? Text("Ticket", m.Ticket, int.MaxValue)
            ?? (IsLowerHex(m.Ticket, 2, RankedProtocol.MaxTicketHexLength)
                ? null
                : $"Ticket must be even-length lowercase hex of 2-{RankedProtocol.MaxTicketHexLength} characters"),
        ShotMessage m => Count("RoundId", m.RoundId)
            ?? Count("Sequence", m.Sequence)
            ?? Count("TargetId", m.TargetId)
            ?? Range("TargetTick", m.TargetTick, 0, RankedProtocol.DurationTicks - 1)
            ?? Span("X", m.X, PayloadLimits.MinX, PayloadLimits.MaxXExclusive)
            ?? Span("Y", m.Y, PayloadLimits.MinY, PayloadLimits.MaxYExclusive),
        StopRoundMessage m => Count("RoundId", m.RoundId)
            ?? (RankedStopReasons.IsKnown(m.Reason) ? null : "Reason unknown"),
        PongMessage m => Count("PingId", m.PingId),
        BindMessage m => ValidateToken(m.Token),
        LeaderboardMessage m => Range("RequestId", m.RequestId, 1, int.MaxValue)
            ?? ValidateLeaderboardPart(m),
        _ => null,
    };

    public static string? Validate(RankedServerMessage? message) => message switch
    {
        null => NullPayload,
        WelcomeMessage m => (m.SteamId == 0 ? "SteamId out of range" : null)
            ?? Length("ServerVersion", m.ServerVersion, 1, PayloadLimits.MaxStringLength)
            ?? Ascii("BoardId", m.BoardId, 1, PayloadLimits.MaxStringLength)
            ?? ValidateTiming(m.Timing)
            ?? ValidateBest(m.Best),
        RoundStartingMessage m => Count("RoundId", m.RoundId)
            ?? Range("CountdownMs", m.CountdownMs, 0, 10000)
            ?? Text("RulesHash", m.RulesHash, 64)
            ?? (IsLowerHex(m.RulesHash, 64, 64) ? null : "RulesHash must be 64 lowercase hex characters"),
        TargetSpawnedMessage m => Count("RoundId", m.RoundId)
            ?? Count("TargetId", m.TargetId)
            ?? Range("RoundTick", m.RoundTick, 0, RankedProtocol.DurationTicks - 1)
            ?? Range("StartTick", m.StartTick, 0, RankedProtocol.MaxStartTick)
            ?? ValidateState(m.State),
        TargetChangedMessage m => Count("RoundId", m.RoundId)
            ?? Count("TargetId", m.TargetId)
            ?? Range("TargetTick", m.TargetTick, 0, RankedProtocol.DurationTicks - 1)
            ?? ValidateState(m.State),
        ShotDecidedMessage m => Count("RoundId", m.RoundId)
            ?? Count("Sequence", m.Sequence)
            ?? Count("TargetId", m.TargetId)
            ?? Count("Hits", m.Hits)
            ?? Count("Misses", m.Misses)
            ?? (RankedShotStatuses.IsKnown(m.Status) ? null : "Status unknown")
            ?? OptionalText("Reason", m.Reason, PayloadLimits.MaxStringLength),
        RoundEndedMessage m => ValidateRoundEnded(m),
        PingMessage m => Count("PingId", m.PingId)
            ?? Range("RttMs", m.RttMs, 0, MaxRttMs),
        ChannelOfferMessage m => Range("Port", m.Port, 1, 65535)
            ?? ValidateToken(m.Token),
        ServerErrorMessage m => (RankedErrorCodes.IsKnown(m.Code) ? null : "Code unknown")
            ?? Text("Message", m.Message, PayloadLimits.MaxMessageLength),
        LeaderboardBusyMessage m => Range("RequestId", m.RequestId, 1, int.MaxValue),
        LeaderboardPageMessage m => Range("RequestId", m.RequestId, 1, int.MaxValue)
            ?? Ascii("BoardId", m.BoardId, 1, PayloadLimits.MaxStringLength)
            ?? ValidateLeaderboardPage(m),
        _ => null,
    };

    private static string? ValidateLeaderboardPart(LeaderboardMessage m)
    {
        if (m.FriendIds is null)
            return "FriendIds is null";

        int count = m.FriendIds.Length;
        bool valid = (m.Kind, m.Part, m.Last) switch
        {
            (RankedLeaderboardKinds.Top, 0, true) => count == 0,
            (RankedLeaderboardKinds.Friends, 0, true) => count <= RankedProtocol.MaxFriendIdsPerPart,
            (RankedLeaderboardKinds.Friends, 0, false) => count == RankedProtocol.MaxFriendIdsPerPart,
            (RankedLeaderboardKinds.Friends, 1, true) => count is >= 1 and <= RankedProtocol.MaxFriendIdsPerPart,
            _ => false,
        };
        if (!valid)
            return "Invalid leaderboard part";
        return Array.IndexOf(m.FriendIds, 0UL) >= 0 ? "FriendId out of range" : null;
    }

    private static string? ValidateLeaderboardPage(LeaderboardPageMessage m)
    {
        const int pageSize = RankedProtocol.LeaderboardPageSize;
        int limit = m.Kind switch
        {
            RankedLeaderboardKinds.Top => RankedProtocol.MaxTopEntries,
            RankedLeaderboardKinds.Friends => RankedProtocol.MaxFriendIds,
            _ => 0,
        };
        if (limit == 0)
            return "Kind unknown";
        if (m.Page < 0 || m.Page > (limit - 1) / pageSize)
            return "Page out of range";
        if (m.Entries is null)
            return "Entries is null";

        int remaining = limit - m.Page * pageSize;
        if (m.Last)
        {
            if (m.Entries.Length > Math.Min(remaining, pageSize) || (m.Entries.Length == 0 && m.Page != 0))
                return "Invalid final leaderboard page";
        }
        else if (m.Entries.Length != pageSize || remaining <= pageSize)
            return "Invalid non-final leaderboard page";

        foreach (var entry in m.Entries)
        {
            if (ValidateLeaderboardEntry(entry) is { } error)
                return error;
        }
        return m.YourEntry is null ? null : ValidateLeaderboardEntry(m.YourEntry);
    }

    private static string? ValidateLeaderboardEntry(LeaderboardEntryDto? entry) => entry is null
        ? "Entry is null"
        : Range("Rank", entry.Rank, 1, int.MaxValue)
            ?? (entry.SteamId == 0 ? "SteamId out of range" : null)
            ?? Count("Score", entry.Score)
            ?? Count("Misses", entry.Misses)
            ?? (entry.AchievedUtc is { Length: 24 }
                && DateTime.TryParseExact(entry.AchievedUtc, RankedProtocol.AchievedUtcFormat,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                ? null : "AchievedUtc must be UTC with milliseconds");

    private static string? ValidateToken(string? token) =>
        Text("Token", token, RankedProtocol.ChannelTokenHexLength)
            ?? (IsLowerHex(token, RankedProtocol.ChannelTokenHexLength, RankedProtocol.ChannelTokenHexLength)
                ? null
                : $"Token must be {RankedProtocol.ChannelTokenHexLength} lowercase hex characters");

    private static string? ValidateRoundEnded(RoundEndedMessage m)
    {
        var terminal = m.Terminal switch
        {
            RankedTerminals.Completed => m.AbortReason is null ? null : "AbortReason must be null unless aborted",
            RankedTerminals.Aborted => m.AbortReason is null
                ? "AbortReason required when aborted"
                : OptionalText("AbortReason", m.AbortReason, PayloadLimits.MaxStringLength),
            _ => "Terminal unknown",
        };
        return Count("RoundId", m.RoundId)
            ?? terminal
            ?? Count("Score", m.Score)
            ?? Count("Hits", m.Hits)
            ?? Count("Misses", m.Misses)
            ?? Count("Expired", m.Expired)
            ?? Count("Rejected", m.Rejected)
            ?? Range("AccuracyBasisPoints", m.AccuracyBasisPoints, 0, 10000)
            ?? (m.MedianAcquisitionTicks is { } median ? Count("MedianAcquisitionTicks", median) : null)
            ?? (m.MeanAcquisitionTicksX1000 is { } mean ? Count("MeanAcquisitionTicksX1000", mean) : null)
            ?? (m.Rank is { } rank ? Range("Rank", rank, 1, int.MaxValue) : null);
    }

    private static string? ValidateTiming(TimingRulesDto? t) => t is null
        ? "Timing is null"
        : Range("Timing.Version", t.Version, 1, int.MaxValue)
            ?? Range("Timing.RenderMarginTicks", t.RenderMarginTicks, 0, 30)
            ?? Range("Timing.JitterTicks", t.JitterTicks, 0, 30)
            ?? Range("Timing.CapTicks", t.CapTicks, 1, 120)
            ?? Range("Timing.MaxAgeTicks", t.MaxAgeTicks, t.CapTicks, 240)
            ?? Range("Timing.PingIntervalMs", t.PingIntervalMs, 50, 2000)
            ?? Range("Timing.PingWindow", t.PingWindow, 1, 64);

    private static string? ValidateBest(BestEntryDto? b) => b is null
        ? null
        : Count("Best.Score", b.Score)
            ?? Count("Best.Misses", b.Misses)
            ?? Range("Best.Rank", b.Rank, 1, int.MaxValue);

    private static string? ValidateState(ChaosStateDto? s) => s is null
        ? "State is null"
        : LongSpan("State.X", s.X, StateMinX, StateMaxXExclusive)
            ?? LongSpan("State.Y", s.Y, StateMinY, StateMaxYExclusive)
            ?? Speed("State.Vx", s.Vx)
            ?? Speed("State.Vy", s.Vy)
            ?? Speed("State.Dx", s.Dx)
            ?? Speed("State.Dy", s.Dy);

    private static string? Speed(string name, long value) =>
        value < -RankedProtocol.MaxSpeedQ8 || value > RankedProtocol.MaxSpeedQ8 ? $"{name} out of range" : null;

    private static string? Count(string name, long value) => value < 0 ? $"{name} must be >= 0" : null;

    // Inclusive on both ends.
    private static string? Range(string name, int value, int min, int max) =>
        value < min || value > max ? $"{name} out of range" : null;

    private static string? Span(string name, int value, int minInclusive, int maxExclusive) =>
        value < minInclusive || value >= maxExclusive ? $"{name} out of range" : null;

    private static string? LongSpan(string name, long value, long minInclusive, long maxExclusive) =>
        value < minInclusive || value >= maxExclusive ? $"{name} out of range" : null;

    private static string? Text(string name, string? value, int max) =>
        value is null ? $"{name} is null" : value.Length > max ? $"{name} too long" : null;

    private static string? OptionalText(string name, string? value, int max) =>
        value is not null && value.Length > max ? $"{name} too long" : null;

    private static string? Length(string name, string? value, int minLength, int maxLength) =>
        value is null ? $"{name} is null" : value.Length < minLength || value.Length > maxLength ? $"{name} out of range" : null;

    private static string? Ascii(string name, string? value, int minLength, int maxLength)
    {
        if (value is null)
            return $"{name} is null";
        if (value.Length < minLength || value.Length > maxLength)
            return $"{name} out of range";
        foreach (var c in value)
        {
            if (c < ' ' || c > '~')
                return $"{name} out of range";
        }
        return null;
    }

    private static bool IsLowerHex(string? value, int minLength, int maxLength)
    {
        if (value is null || value.Length < minLength || value.Length > maxLength || value.Length % 2 != 0)
            return false;
        foreach (var c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
                return false;
        }
        return true;
    }
}
