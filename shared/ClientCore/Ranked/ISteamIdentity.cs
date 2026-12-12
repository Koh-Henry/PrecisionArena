using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.ClientCore;

/// <summary>The signed-in Steam user. A ticket proves the Steam ID to the server and is cancelled once sign-in is over.</summary>
public interface ISteamIdentity
{
    ulong SteamId { get; }

    /// <summary>A session ticket for the ranked server, once Steam says it's ready. Names no recipient.</summary>
    Task<byte[]> GetTicketAsync(CancellationToken cancellationToken);

    /// <summary>Cancels the last ticket requested, and fails one still pending. Does nothing when none was ever requested.</summary>
    void CancelTicket();
}
