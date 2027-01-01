using System;

namespace PrecisionArena.Server;

public enum SteamBeginAuthResult { Ok, InvalidTicket, DuplicateRequest, InvalidVersion, GameMismatch, ExpiredTicket }

public enum SteamAuthResponse
{
    Ok, UserNotConnectedToSteam, NoLicenseOrExpired, VacBanned, LoggedInElsewhere, VacCheckTimedOut, AuthTicketCanceled,
    AuthTicketInvalidAlreadyUsed, AuthTicketInvalid, PublisherIssuedBan, AuthTicketNetworkIdentityFailure, Other,
}

/// <summary>The verifier subscribes before starting its pump. The pump owns auth calls, callbacks and session cleanup.</summary>
public interface ISteamGameServerApi
{
    bool LoggedOn { get; }

    SteamBeginAuthResult BeginAuthSession(ReadOnlySpan<byte> ticket, ulong steamId);

    void EndAuthSession(ulong steamId);

    /// <summary>Runs Steam's callbacks; the events below are raised from inside it.</summary>
    void RunCallbacks();

    event Action<ulong, SteamAuthResponse>? AuthResponse;

    event Action<bool>? LogOnChanged;
}
