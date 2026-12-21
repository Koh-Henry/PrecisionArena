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
    private readonly Lock _gate = new();

    // Guarded by _gate. Each Steam ID's pending and open verifications, oldest first; each removes only its own entry.
    private readonly Dictionary<ulong, List<Attempt>> _open = new();
    private int _calls;

    public static byte[] TicketFor(ulong steamId) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ticket-{steamId}"));

    /// <summary>When set, every verification returns it. Null: Accepted exactly for <see cref="TicketFor"/> the Steam ID.</summary>
    public IdentityVerdict? ForcedVerdict { get; set; }

    /// <summary>When true, verification never answers until it is cancelled.</summary>
    public bool Hang { get; set; }

    /// <summary>When set, verification ignores cancellation, waits this long, then returns Accepted.</summary>
    public TimeSpan? AcceptAfter { get; set; }

    /// <summary>Verifications started; each can be withdrawn once it is counted.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>The Steam IDs whose session was disposed, once each.</summary>
    public IReadOnlyCollection<ulong> Ended => _ended.ToArray();

    /// <summary>
    /// Reports Steam withdrawing the ticket of the player's latest pending or open session, at most once; throws when
    /// there is none. A verification that returned without a session, or a disposed session, is no longer withdrawable.
    /// </summary>
    public void Withdraw(ulong steamId, string reason)
    {
        Attempt? attempt = null;
        lock (_gate)
        {
            if (_open.TryGetValue(steamId, out var entries))
            {
                attempt = entries[^1];
                attempt.Lease?.Invalidate();
            }
        }

        if (attempt is null)
        {
            throw new InvalidOperationException($"no pending or open session for {steamId} to withdraw");
        }

        attempt.Withdrawn(reason);
    }

    public async Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken)
    {
        var entry = new Attempt(Once(withdrawn));
        Add(steamId, entry);
        Interlocked.Increment(ref _calls);
        IdentityResult result;
        try
        {
            result = await VerifyCoreAsync(steamId, ticket, entry, cancellationToken);
        }
        catch
        {
            Remove(steamId, entry);
            throw;
        }

        if (result.Session is null)
        {
            Remove(steamId, entry);
        }

        return result;
    }

    private async Task<IdentityResult> VerifyCoreAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Attempt entry, CancellationToken cancellationToken)
    {
        if (AcceptAfter is { } delay)
        {
            await Task.Delay(delay);
            return Open(steamId, entry);
        }

        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (ForcedVerdict is { } forced)
        {
            return forced switch
            {
                IdentityVerdict.Accepted => Open(steamId, entry),
                IdentityVerdict.Rejected => IdentityResult.Rejected,
                _ => IdentityResult.Unavailable,
            };
        }

        return ticket.Span.SequenceEqual(TicketFor(steamId)) ? Open(steamId, entry) : IdentityResult.Rejected;
    }

    private IdentityResult Open(ulong steamId, Attempt entry)
    {
        lock (_gate)
        {
            // As in Steam, an accepted ticket supersedes the previous verification for this ID only.
            foreach (var previous in _open[steamId])
            {
                previous.Lease?.Invalidate();
            }

            var result = IdentityResult.Accepted(new Session(this, steamId, entry));
            entry.Lease = result.Lease;
            return result;
        }
    }

    private void Add(ulong steamId, Attempt entry)
    {
        lock (_gate)
        {
            if (!_open.TryGetValue(steamId, out var entries))
            {
                _open[steamId] = entries = new List<Attempt>();
            }

            entries.Add(entry);
        }
    }

    private void Remove(ulong steamId, Attempt entry)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(steamId, out var entries) && entries.Remove(entry) && entries.Count == 0)
            {
                _open.Remove(steamId);
            }
        }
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

    private sealed class Attempt(Action<string> withdrawn)
    {
        public Action<string> Withdrawn { get; } = withdrawn;
        public SignInLease? Lease { get; set; }
    }

    private sealed class Session(FakeIdentityVerifier owner, ulong steamId, Attempt entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Remove(steamId, entry);
                owner._ended.Enqueue(steamId);
            }
        }
    }
}
