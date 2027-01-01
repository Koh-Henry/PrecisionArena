using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>A test-only login: a ticket proves a Steam ID when it is exactly <see cref="TicketFor"/> that ID.</summary>
public sealed class FakeIdentityVerifier : IIdentityVerifier
{
    private readonly ConcurrentQueue<ulong> _ended = new();
    private readonly Lock _gate = new();

    // Only the most recently accepted session for each Steam ID can receive a withdrawal.
    private readonly Dictionary<ulong, (Session Session, SignInLease Lease, Action<string> Withdrawn)> _open = new();
    private int _calls;

    public static byte[] TicketFor(ulong steamId) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ticket-{steamId}"));

    /// <summary>When set, every verification returns it. Null: Accepted exactly for <see cref="TicketFor"/> the Steam ID.</summary>
    public IdentityVerdict? ForcedVerdict { get; set; }

    /// <summary>When true, verification never answers until it is cancelled.</summary>
    public bool Hang { get; set; }

    /// <summary>When set, verification ignores cancellation, waits this long, then returns Accepted.</summary>
    public TimeSpan? AcceptAfter { get; set; }

    /// <summary>Verifications started, including pending and rejected calls.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The Steam IDs whose session was disposed, once each.</summary>
    public IReadOnlyCollection<ulong> Ended => _ended.ToArray();

    /// <summary>Waits for the first session disposal for this player, including one already recorded.</summary>
    public async Task WaitForEndedAsync(ulong steamId, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!_ended.Contains(steamId))
        {
            if (watch.Elapsed >= timeout)
            {
                throw new TimeoutException($"No login session for {steamId} was disposed within {timeout}.");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>Reports Steam withdrawing an accepted ticket. A pending verification has no session to withdraw.</summary>
    public void Withdraw(ulong steamId, string reason)
    {
        Action<string> withdrawn;
        lock (_gate)
        {
            if (!_open.Remove(steamId, out var entry))
            {
                throw new InvalidOperationException($"no accepted session for {steamId} to withdraw");
            }

            entry.Lease.Invalidate();
            withdrawn = entry.Withdrawn;
        }

        withdrawn(reason);
    }

    public async Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (AcceptAfter is { } delay)
        {
            await Task.Delay(delay);
            return Open(steamId, withdrawn);
        }

        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (ForcedVerdict is { } forced)
        {
            return forced switch
            {
                IdentityVerdict.Accepted => Open(steamId, withdrawn),
                IdentityVerdict.Rejected => IdentityResult.Rejected,
                _ => IdentityResult.Unavailable,
            };
        }

        return ticket.Span.SequenceEqual(TicketFor(steamId)) ? Open(steamId, withdrawn) : IdentityResult.Rejected;
    }

    private IdentityResult Open(ulong steamId, Action<string> withdrawn)
    {
        lock (_gate)
        {
            // As in Steam, an accepted ticket supersedes the previous verification for this ID only.
            if (_open.TryGetValue(steamId, out var previous))
            {
                previous.Lease.Invalidate();
            }

            var session = new Session(this, steamId);
            var result = IdentityResult.Accepted(session);
            _open[steamId] = (session, result.Lease, withdrawn);
            return result;
        }
    }

    private void End(ulong steamId, Session session)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(steamId, out var current) && current.Session == session)
            {
                _open.Remove(steamId);
            }
        }

        _ended.Enqueue(steamId);
    }

    private sealed class Session(FakeIdentityVerifier owner, ulong steamId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.End(steamId, this);
            }
        }
    }
}
