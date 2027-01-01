using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Steamworks;

namespace PrecisionArena.Server;

/// <summary>
/// The real Steam game server behind <see cref="ISteamGameServerApi"/> (Steamworks.NET). Exempt from coverage: no test loads
/// Valve's natives. The host initializes Steam before starting the verifier and shuts it down after the
/// verifier exits. Session operations, callbacks and logon retries run on the verifier's pump thread.
/// </summary>
[ExcludeFromCodeCoverage]
public sealed partial class SteamworksGameServerApi : ISteamGameServerApi, IDisposable
{
    private const long LogOnRetryMs = 30_000;

    // Callback<T> objects are collected (and unregistered) unless something references them.
    private readonly List<object> _callbacks = new();
    private bool _loggedOn;
    private bool _disposed;
    private long _retryAtMs = -1;

    private SteamworksGameServerApi()
    {
    }

    public bool LoggedOn => _loggedOn;

    public event Action<ulong, SteamAuthResponse>? AuthResponse;

    public event Action<bool>? LogOnChanged;

    /// <summary>
    /// Sets SteamAppId for this process (and for the native libraries on Linux), starts the game server in authentication mode with the query port
    /// shared with the game socket, logs on anonymously and never advertises. False with a reason when Steam's library
    /// can't start (a missing native file included); it never throws for that.
    /// </summary>
    public static bool TryStart(uint appId, ushort gamePort, string version, out SteamworksGameServerApi? api, out string error)
    {
        api = null;
        try
        {
            string id = appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Environment.SetEnvironmentVariable("SteamAppId", id);
            if (!OperatingSystem.IsWindows())
            {
                // .NET's copy of the environment is not the one Valve's native libraries read with getenv.
                if (SetEnv("SteamAppId", id, 1) != 0)
                {
                    error = "setenv failed for SteamAppId";
                    return false;
                }
            }

            ESteamAPIInitResult init = GameServer.InitEx(0, gamePort, Constants.STEAMGAMESERVER_QUERY_PORT_SHARED,
                EServerMode.eServerModeAuthentication, version, out string message);
            if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
            {
                // The message is meaningful only on failure (it is uninitialised memory on success).
                error = $"{init}: {message}";
                return false;
            }

            var created = new SteamworksGameServerApi();
            created.Register();
            SteamGameServer.SetModDir("spacewar");
            SteamGameServer.SetProduct("SteamworksExample");
            SteamGameServer.SetGameDescription("PrecisionArena ranked");
            SteamGameServer.SetDedicatedServer(true);
            SteamGameServer.LogOnAnonymous();
            SteamGameServer.SetAdvertiseServerActive(false);
            api = created;
            error = string.Empty;
            return true;
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                                      or InvalidOperationException or TypeInitializationException)
        {
            error = e.Message;
            return false;
        }
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);

    public SteamBeginAuthResult BeginAuthSession(ReadOnlySpan<byte> ticket, ulong steamId)
    {
        byte[] bytes = ticket.ToArray();
        return SteamGameServer.BeginAuthSession(bytes, bytes.Length, new CSteamID(steamId)) switch
        {
            EBeginAuthSessionResult.k_EBeginAuthSessionResultOK => SteamBeginAuthResult.Ok,
            EBeginAuthSessionResult.k_EBeginAuthSessionResultInvalidTicket => SteamBeginAuthResult.InvalidTicket,
            EBeginAuthSessionResult.k_EBeginAuthSessionResultDuplicateRequest => SteamBeginAuthResult.DuplicateRequest,
            EBeginAuthSessionResult.k_EBeginAuthSessionResultInvalidVersion => SteamBeginAuthResult.InvalidVersion,
            EBeginAuthSessionResult.k_EBeginAuthSessionResultGameMismatch => SteamBeginAuthResult.GameMismatch,
            EBeginAuthSessionResult.k_EBeginAuthSessionResultExpiredTicket => SteamBeginAuthResult.ExpiredTicket,
            _ => SteamBeginAuthResult.InvalidTicket,
        };
    }

    public void EndAuthSession(ulong steamId) => SteamGameServer.EndAuthSession(new CSteamID(steamId));

    public void RunCallbacks()
    {
        if (_disposed)
        {
            return;
        }

        if (_retryAtMs >= 0 && Environment.TickCount64 >= _retryAtMs)
        {
            _retryAtMs = -1;
            SteamGameServer.LogOnAnonymous();
        }

        GameServer.RunCallbacks();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _retryAtMs = -1;
        SteamGameServer.LogOff();
        GameServer.Shutdown();
        _callbacks.Clear();
    }

    private void Register()
    {
        _callbacks.Add(Callback<ValidateAuthTicketResponse_t>.CreateGameServer(r =>
            AuthResponse?.Invoke(r.m_SteamID.m_SteamID, Map(r.m_eAuthSessionResponse))));
        _callbacks.Add(Callback<SteamServersConnected_t>.CreateGameServer(_ => SetLoggedOn(true)));
        _callbacks.Add(Callback<SteamServersDisconnected_t>.CreateGameServer(_ => SetLoggedOn(false)));
        _callbacks.Add(Callback<SteamServerConnectFailure_t>.CreateGameServer(r =>
        {
            SetLoggedOn(false);
            if (!r.m_bStillRetrying)
            {
                // Steam has given up: ask again in 30 s, from the pump (RunCallbacks), never from a timer thread.
                _retryAtMs = Environment.TickCount64 + LogOnRetryMs;
            }
        }));
    }

    private void SetLoggedOn(bool loggedOn)
    {
        _loggedOn = loggedOn;
        LogOnChanged?.Invoke(loggedOn);
    }

    private static SteamAuthResponse Map(EAuthSessionResponse response) => response switch
    {
        EAuthSessionResponse.k_EAuthSessionResponseOK => SteamAuthResponse.Ok,
        EAuthSessionResponse.k_EAuthSessionResponseUserNotConnectedToSteam => SteamAuthResponse.UserNotConnectedToSteam,
        EAuthSessionResponse.k_EAuthSessionResponseNoLicenseOrExpired => SteamAuthResponse.NoLicenseOrExpired,
        EAuthSessionResponse.k_EAuthSessionResponseVACBanned => SteamAuthResponse.VacBanned,
        EAuthSessionResponse.k_EAuthSessionResponseLoggedInElseWhere => SteamAuthResponse.LoggedInElsewhere,
        EAuthSessionResponse.k_EAuthSessionResponseVACCheckTimedOut => SteamAuthResponse.VacCheckTimedOut,
        EAuthSessionResponse.k_EAuthSessionResponseAuthTicketCanceled => SteamAuthResponse.AuthTicketCanceled,
        EAuthSessionResponse.k_EAuthSessionResponseAuthTicketInvalidAlreadyUsed => SteamAuthResponse.AuthTicketInvalidAlreadyUsed,
        EAuthSessionResponse.k_EAuthSessionResponseAuthTicketInvalid => SteamAuthResponse.AuthTicketInvalid,
        EAuthSessionResponse.k_EAuthSessionResponsePublisherIssuedBan => SteamAuthResponse.PublisherIssuedBan,
        EAuthSessionResponse.k_EAuthSessionResponseAuthTicketNetworkIdentityFailure => SteamAuthResponse.AuthTicketNetworkIdentityFailure,
        _ => SteamAuthResponse.Other,
    };
}
