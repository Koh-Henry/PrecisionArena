using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.Server;

public enum IdentityVerdict { Accepted, Rejected, Unavailable }

/// <summary>Proves that a hello's session ticket belongs to the Steam ID it names.</summary>
public interface IIdentityVerifier
{
    /// <summary>Accepted only when the ticket proves the Steam ID. Never throws for a bad ticket.</summary>
    Task<IdentityVerdict> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, CancellationToken cancellationToken);

    /// <summary>Ends the login session of a player who was accepted, once their connection closes.</summary>
    void End(ulong steamId);
}
