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
    private int _calls;

    public static byte[] TicketFor(ulong steamId) =>
        Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ticket-{steamId}"));

    /// <summary>When set, every verification returns it. Null: Accepted exactly for <see cref="TicketFor"/> the Steam ID.</summary>
    public IdentityVerdict? ForcedVerdict { get; set; }

    /// <summary>When true, verification never answers until it is cancelled.</summary>
    public bool Hang { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    public IReadOnlyCollection<ulong> Ended => _ended.ToArray();

    public async Task<IdentityVerdict> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (ForcedVerdict is { } forced)
        {
            return forced;
        }

        return ticket.Span.SequenceEqual(TicketFor(steamId)) ? IdentityVerdict.Accepted : IdentityVerdict.Rejected;
    }

    public void End(ulong steamId) => _ended.Enqueue(steamId);
}
