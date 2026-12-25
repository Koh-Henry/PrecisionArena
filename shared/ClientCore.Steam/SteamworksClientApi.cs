using System;
using System.Diagnostics.CodeAnalysis;
using Steamworks;

namespace PrecisionArena.ClientCore.Steam;

/// <summary>The real Steam client calls (Steamworks.NET). Exempt from coverage: no test loads Valve's natives.</summary>
[ExcludeFromCodeCoverage]
internal sealed class SteamworksClientApi : ISteamClientApi
{
    // Callback<T> is unregistered when collected, so the field keeps it alive.
    private Callback<GetAuthSessionTicketResponse_t>? _ticketReady;
    private Callback<SteamShutdown_t>? _shutdownRequested;

    public event Action<uint, bool>? TicketReady;
    public event Action? ShutdownRequested;

    public ulong SteamId => SteamUser.GetSteamID().m_SteamID;

    public bool LoggedOn => SteamUser.BLoggedOn();

    /// <summary>The App ID comes from steam_appid.txt in the working directory; this never calls RestartAppIfNecessary.</summary>
    public SteamInitResult Init(out string detail)
    {
        detail = string.Empty;
        try
        {
            ESteamAPIInitResult result = SteamAPI.InitEx(out string message);
            if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
            {
                // The message is meaningful only on failure.
                detail = message;
                return result switch
                {
                    ESteamAPIInitResult.k_ESteamAPIInitResult_NoSteamClient => SteamInitResult.NoSteamClient,
                    ESteamAPIInitResult.k_ESteamAPIInitResult_VersionMismatch => SteamInitResult.VersionMismatch,
                    _ => SteamInitResult.Failed,
                };
            }

            try
            {
                _ticketReady = Callback<GetAuthSessionTicketResponse_t>.Create(
                    r => TicketReady?.Invoke(r.m_hAuthTicket.m_HAuthTicket, r.m_eResult == EResult.k_EResultOK));
                _shutdownRequested = Callback<SteamShutdown_t>.Create(_ => ShutdownRequested?.Invoke());
            }
            catch
            {
                SteamAPI.Shutdown();
                throw;
            }
            return SteamInitResult.Ok;
        }
        catch (Exception e) when (MissingRuntime(e))
        {
            detail = e.Message;
            return SteamInitResult.NativeLibraryMissing;
        }
        catch (Exception e) when (e is InvalidOperationException or TypeInitializationException)
        {
            detail = e.Message;
            return SteamInitResult.Failed;
        }
    }

    internal static bool MissingRuntime(Exception error) =>
        error.GetBaseException() is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException;

    public uint RequestTicket(byte[] buffer, out int length)
    {
        // A default identity (type Invalid) is "no recipient": the server accepts it.
        SteamNetworkingIdentity noRecipient = default;
        HAuthTicket handle = SteamUser.GetAuthSessionTicket(buffer, buffer.Length, out uint written, ref noRecipient);
        length = (int)written;
        return handle.m_HAuthTicket;
    }

    public void CancelTicket(uint handle) => SteamUser.CancelAuthTicket(new HAuthTicket(handle));

    public int ImmediateFriendCount() => SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);

    public ulong ImmediateFriendAt(int index) =>
        SteamFriends.GetFriendByIndex(index, EFriendFlags.k_EFriendFlagImmediate).m_SteamID;

    public string PersonaName(ulong id) => id == SteamId
        ? SteamFriends.GetPersonaName()
        : SteamFriends.GetFriendPersonaName(new CSteamID(id));

    public bool RequestName(ulong id) => SteamFriends.RequestUserInformation(new CSteamID(id), true);

    public void RunCallbacks() => SteamAPI.RunCallbacks();

    public void Shutdown()
    {
        SteamAPI.Shutdown();
        _ticketReady = null;
        _shutdownRequested = null;
    }
}
