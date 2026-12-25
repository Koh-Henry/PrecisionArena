using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>Round reservations, including pending saves and shutdown delivery acknowledgements.</summary>
public interface IRoundCount
{
    int RunningRounds { get; }
}

/// <summary>
/// The server-wide connection state: how many connections are open, in all and per IP address, how many rounds run,
/// which connection each signed-in Steam ID belongs to, and whether the server is draining to stop. Thread-safe. Its lock
/// is the innermost one: nothing is called while it's held, the drain tokens' callbacks included, so a connection may call
/// in under its own lock.
/// </summary>
public sealed class ConnectionRegistry<TConnection> : IRoundCount where TConnection : class
{
    private readonly Lock _gate = new();
    private readonly int _maxConnections;
    private readonly int _maxConnectionsPerAddress;
    private readonly Dictionary<IPAddress, int> _openByAddress = new();
    private readonly Dictionary<ulong, TConnection> _bySteamId = new();
    private readonly int _maxRounds;

    // Cancelled outside _gate: cancelling runs the connections' callbacks, which take their own locks.
    private readonly CancellationTokenSource _drainStarted = new();
    private readonly CancellationTokenSource _drainEnded = new();

    // Guarded by _gate. _noRounds is there only while someone waits for the running rounds to end.
    private int _open;
    private int _runningRounds;
    private bool _draining;
    private TaskCompletionSource? _noRounds;

    public ConnectionRegistry(int maxConnections, int maxConnectionsPerAddress, int maxRounds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnections);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnectionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRounds);
        _maxConnections = maxConnections;
        _maxConnectionsPerAddress = maxConnectionsPerAddress;
        _maxRounds = maxRounds;
    }

    // Bound synchronous board reads on the thread pool shared with the socket pumps.
    internal SemaphoreSlim BoardReads { get; } = new(2, 2);

    internal KeyValuePair<ulong, TConnection>[] SignedIn()
    {
        lock (_gate)
        {
            return [.. _bySteamId];
        }
    }

    /// <summary>Connections admitted and not yet ended, signed in or not.</summary>
    public int OpenConnections
    {
        get
        {
            lock (_gate)
            {
                return _open;
            }
        }
    }

    /// <summary>
    /// Places taken by rounds running or saving, and during the drain by results awaiting acknowledgement.
    /// </summary>
    public int RunningRounds
    {
        get
        {
            lock (_gate)
            {
                return _runningRounds;
            }
        }
    }

    /// <summary>True once <see cref="BeginDrain"/> has been called: no admission or round start succeeds from then on.</summary>
    public bool IsDraining
    {
        get
        {
            lock (_gate)
            {
                return _draining;
            }
        }
    }

    /// <summary>Cancelled by <see cref="BeginDrain"/>: a connection without a round closes, and one with a round once it ends.</summary>
    public CancellationToken DrainStarted => _drainStarted.Token;

    /// <summary>Cancelled by <see cref="EndDrain"/>: every connection left closes, and its round is aborted.</summary>
    public CancellationToken DrainEnded => _drainEnded.Token;

    /// <summary>Refuses every admission and round start from now on, then cancels <see cref="DrainStarted"/>. A second call does nothing.</summary>
    /// <remarks>The refusals are set under the lock, so a round whose start succeeded is already counted in <see cref="RunningRounds"/>.</remarks>
    public void BeginDrain()
    {
        lock (_gate)
        {
            _draining = true;
        }

        _drainStarted.Cancel();
    }

    /// <summary>Cancels <see cref="DrainEnded"/>. A second call does nothing.</summary>
    public void EndDrain() => _drainEnded.Cancel();

    /// <summary>Completes once no round holds a place. Only after <see cref="BeginDrain"/> does that mean none will run again.</summary>
    public Task WhenNoRoundsAsync(CancellationToken cancellationToken)
    {
        Task noRounds;
        lock (_gate)
        {
            if (_runningRounds == 0)
            {
                return Task.CompletedTask;
            }

            // The last EndRound comes under a connection's lock, so whoever waits must carry on elsewhere.
            _noRounds ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            noRounds = _noRounds.Task;
        }

        return noRounds.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Reserves a place for a round; false when the cap is reached or the server is draining. Every true is answered by one
    /// <see cref="EndRound"/>.
    /// </summary>
    public bool TryStartRound()
    {
        lock (_gate)
        {
            if (_draining || _runningRounds >= _maxRounds)
            {
                return false;
            }

            _runningRounds++;
            return true;
        }
    }

    /// <summary>Releases a place <see cref="TryStartRound"/> reserved. Throws when none is reserved.</summary>
    public void EndRound()
    {
        TaskCompletionSource? noRounds = null;
        lock (_gate)
        {
            if (_runningRounds == 0)
            {
                throw new InvalidOperationException("EndRound was called with no round running.");
            }

            _runningRounds--;
            if (_runningRounds == 0)
            {
                noRounds = _noRounds;
                _noRounds = null;
            }
        }

        noRounds?.SetResult();
    }

    /// <summary>Counts the connection in; refusal is RankedErrorCodes.Busy over a cap, ServerShutdown while draining. IPv4-mapped addresses count as IPv4.</summary>
    /// <remarks>Disposing the admission, once the connection has ended, frees its place; a second dispose does nothing.</remarks>
    public bool TryAdmit(IPAddress address, [NotNullWhen(true)] out IDisposable? admission, [NotNullWhen(false)] out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress key = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        lock (_gate)
        {
            if (_draining)
            {
                admission = null;
                refusal = RankedErrorCodes.ServerShutdown;
                return false;
            }

            int fromAddress = _openByAddress.GetValueOrDefault(key);
            if (_open >= _maxConnections || fromAddress >= _maxConnectionsPerAddress)
            {
                admission = null;
                refusal = RankedErrorCodes.Busy;
                return false;
            }

            _open++;
            _openByAddress[key] = fromAddress + 1;
        }

        admission = new Admission(this, key);
        refusal = null;
        return true;
    }

    /// <summary>Makes the connection the Steam ID's own and returns the one it displaces, or null.</summary>
    public TConnection? SignIn(ulong steamId, TConnection connection)
    {
        TrySignIn(steamId, connection, null, out var displaced);
        return displaced;
    }

    /// <summary>
    /// Check the verifier's lease inside the same lock that assigns the ID. A newer sign-in cannot
    /// slip between the check and the assignment, even if it has already signed out again.
    /// </summary>
    internal bool TrySignIn(ulong steamId, TConnection connection, SignInLease? lease, out TConnection? displaced)
    {
        ArgumentNullException.ThrowIfNull(connection);
        lock (_gate)
        {
            if (lease is { IsCurrent: false })
            {
                displaced = null;
                return false;
            }

            _bySteamId.TryGetValue(steamId, out displaced);
            _bySteamId[steamId] = connection;
            if (ReferenceEquals(displaced, connection))
            {
                displaced = null;
            }

            return true;
        }
    }

    /// <summary>Removes the Steam ID only while this connection is still its own.</summary>
    public void SignOut(ulong steamId, TConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        lock (_gate)
        {
            if (_bySteamId.TryGetValue(steamId, out TConnection? own) && ReferenceEquals(own, connection))
            {
                _bySteamId.Remove(steamId);
            }
        }
    }

    private void Release(IPAddress key)
    {
        lock (_gate)
        {
            _open--;
            int fromAddress = _openByAddress[key] - 1;
            if (fromAddress == 0)
            {
                _openByAddress.Remove(key);
            }
            else
            {
                _openByAddress[key] = fromAddress;
            }
        }
    }

    private sealed class Admission(ConnectionRegistry<TConnection> registry, IPAddress key) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                registry.Release(key);
            }
        }
    }
}
