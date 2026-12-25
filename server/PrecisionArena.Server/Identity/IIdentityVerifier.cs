using System;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.Server;

public enum IdentityVerdict { Accepted, Rejected, Unavailable }

/// <summary>
/// One verification's right to sign in. Superseding the ticket prevents a late admission, without
/// displacing an already admitted player until the replacement has passed all checks.
/// </summary>
public sealed class SignInLease
{
    private volatile bool _current;

    internal SignInLease(bool current) => _current = current;

    public bool IsCurrent => _current;

    public void Invalidate() => _current = false;
}

/// <summary><see cref="Session"/> is set exactly when Accepted. Disposing it ends the Steam session; the second dispose does nothing.</summary>
public sealed record IdentityResult(IdentityVerdict Verdict, IDisposable? Session)
{
    public SignInLease Lease { get; } = new(Verdict == IdentityVerdict.Accepted && Session is not null);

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
    /// disposed, with Steam's reason, if Steam later withdraws the ticket. Invalidate the accepted result's lease
    /// before superseding that verification or notifying the connection of a withdrawal.
    /// </summary>
    Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken);
}
