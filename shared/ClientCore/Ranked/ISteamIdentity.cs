namespace PrecisionArena.ClientCore;

/// <summary>The signed-in Steam user. A ticket proves the Steam ID to the server and is cancelled once sign-in is over.</summary>
public interface ISteamIdentity
{
    ulong SteamId { get; }

    byte[] GetTicket();

    void CancelTicket();
}
