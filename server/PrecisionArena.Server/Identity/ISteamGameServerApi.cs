using System;

namespace PrecisionArena.Server;

public enum SteamBeginAuthResult { Ok, InvalidTicket, DuplicateRequest, InvalidVersion, GameMismatch, ExpiredTicket }

public enum SteamAuthResponse
{
    Ok, UserNotConnectedToSteam, NoLicenseOrExpired, VacBanned, LoggedInElsewhere, VacCheckTimedOut, AuthTicketCanceled,
    AuthTicketInvalidAlreadyUsed, AuthTicketInvalid, PublisherIssuedBan, AuthTicketNetworkIdentityFailure, Other,
}

/// <summary>The Steam game-server calls the verifier makes. Every member is used on the verifier's pump thread only.</summary>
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
