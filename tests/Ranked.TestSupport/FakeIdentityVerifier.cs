using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>A test-only login: a ticket proves a Steam ID when it is exactly <see cref="TicketFor"/> that ID.</summary>
public sealed class FakeIdentityVerifier : IIdentityVerifier
{
    private readonly ConcurrentQueue<ulong> _ended = new();
    private readonly ConcurrentDictionary<ulong, Action<string>> _open = new();
    private int _calls;

    public static byte[] TicketFor(ulong steamId) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ticket-{steamId}"));

    /// <summary>When set, every verification returns it. Null: Accepted exactly for <see cref="TicketFor"/> the Steam ID.</summary>
    public IdentityVerdict? ForcedVerdict { get; set; }

    /// <summary>When true, verification never answers until it is cancelled.</summary>
    public bool Hang { get; set; }

    /// <summary>When set, verification ignores cancellation, waits this long, then returns Accepted.</summary>
    public TimeSpan? AcceptAfter { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The Steam IDs whose session was disposed, once each.</summary>
    public IReadOnlyCollection<ulong> Ended => _ended.ToArray();

    /// <summary>Reports Steam withdrawing the ticket of the player's pending or open session, at most once; throws when there is none.</summary>
    public void Withdraw(ulong steamId, string reason)
    {
        if (!_open.TryGetValue(steamId, out var withdrawn))
        {
            throw new InvalidOperationException($"no pending or open session for {steamId} to withdraw");
        }

        withdrawn(reason);
    }

    public async Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        _open[steamId] = Once(withdrawn);
        if (AcceptAfter is { } delay)
        {
            await Task.Delay(delay);
            return Open(steamId);
        }

        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (ForcedVerdict is { } forced)
        {
            return forced switch
            {
                IdentityVerdict.Accepted => Open(steamId),
                IdentityVerdict.Rejected => IdentityResult.Rejected,
                _ => IdentityResult.Unavailable,
            };
        }

        return ticket.Span.SequenceEqual(TicketFor(steamId)) ? Open(steamId) : IdentityResult.Rejected;
    }

    private IdentityResult Open(ulong steamId)
    {
        return IdentityResult.Accepted(new Session(this, steamId));
    }

    private static Action<string> Once(Action<string> withdrawn)
    {
        int called = 0;
        return reason =>
        {
            if (Interlocked.Exchange(ref called, 1) == 0)
            {
                withdrawn(reason);
            }
        };
    }

    private sealed class Session(FakeIdentityVerifier owner, ulong steamId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner._open.TryRemove(steamId, out _);
                owner._ended.Enqueue(steamId);
            }
        }
    }
}
