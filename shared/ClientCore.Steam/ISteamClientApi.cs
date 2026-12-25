using System;

namespace PrecisionArena.ClientCore.Steam;

internal enum SteamInitResult { Ok, NoSteamClient, VersionMismatch, Failed, NativeLibraryMissing }

/// <summary>The Steam calls the identity needs. Every member except <see cref="Init"/> and <see cref="Shutdown"/> is used on the pump thread only.</summary>
internal interface ISteamClientApi
{
    /// <summary>Starts Steam. <paramref name="detail"/> is meaningful only when the result isn't Ok.</summary>
    SteamInitResult Init(out string detail);

    ulong SteamId { get; }

    /// <summary>False while the Steam client is running but signed out: no ticket will be issued.</summary>
    bool LoggedOn { get; }

    /// <summary>Requests a ticket naming no recipient; returns its handle (0 when Steam issued none) and fills the ticket.</summary>
    uint RequestTicket(byte[] buffer, out int length);

    void CancelTicket(uint handle);

    int ImmediateFriendCount();

    ulong ImmediateFriendAt(int index);

    string PersonaName(ulong id);

    /// <summary>True if Steam requested the name, false if the cache can be read immediately.</summary>
    bool RequestName(ulong id);

    void RunCallbacks();

    event Action<uint, bool>? TicketReady;   // handle, ok

    /// <summary>Raised on the pump while the Steam client can still cancel issued tickets.</summary>
    event Action? ShutdownRequested;

    void Shutdown();
}
