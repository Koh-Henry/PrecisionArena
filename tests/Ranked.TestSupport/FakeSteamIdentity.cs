using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>A test-only Steam identity whose ticket the <see cref="FakeIdentityVerifier"/> accepts.</summary>
public sealed class FakeSteamIdentity(ulong steamId) : ISteamIdentity
{
    private int _cancelCalls;

    public ulong SteamId => steamId;

    public int CancelCalls => Volatile.Read(ref _cancelCalls);

    public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => Task.FromResult(FakeIdentityVerifier.TicketFor(steamId));

    public void CancelTicket() => Interlocked.Increment(ref _cancelCalls);
}
