using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.Server;

/// <summary>The server's only verifier until Steam login exists: it fails closed, so the server signs nobody in.</summary>
public sealed class UnavailableIdentityVerifier : IIdentityVerifier
{
    public Task<IdentityVerdict> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, CancellationToken cancellationToken) =>
        Task.FromResult(IdentityVerdict.Unavailable);

    public void End(ulong steamId)
    {
    }
}
