using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.Server;

public enum IdentityVerdict { Accepted, Rejected, Unavailable }

/// <summary><see cref="Session"/> is set exactly when Accepted. Disposing it ends the Steam session; the second dispose does nothing.</summary>
public sealed record IdentityResult(IdentityVerdict Verdict, IDisposable? Session)
{
    public static IdentityResult Rejected { get; } = new(IdentityVerdict.Rejected, null);

    public static IdentityResult Unavailable { get; } = new(IdentityVerdict.Unavailable, null);

    public static IdentityResult Accepted(IDisposable session) => new(IdentityVerdict.Accepted, session);
}

/// <summary>Proves that a hello's session ticket belongs to the Steam ID it names.</summary>
public interface IIdentityVerifier
{
    /// <summary>
    /// Accepted only when the ticket proves the Steam ID; never throws for a bad ticket. A cancelled call leaves no Steam
    /// session open. <paramref name="withdrawn"/> is called at most once, only after Accepted and before the session is
    /// disposed, with Steam's reason, if Steam later withdraws the ticket.
    /// </summary>
    Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken);
}
