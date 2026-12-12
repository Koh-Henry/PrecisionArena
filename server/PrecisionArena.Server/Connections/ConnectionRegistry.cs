using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// The server-wide connection state: how many connections are open, in all and per IP address, and which connection
/// each signed-in Steam ID belongs to. Thread-safe. Its lock is the innermost one: nothing is called while it's held,
/// so a connection may call in under its own lock.
/// </summary>
public sealed class ConnectionRegistry<TConnection> where TConnection : class
{
    private readonly Lock _gate = new();
    private readonly int _maxConnections;
    private readonly int _maxConnectionsPerAddress;
    private readonly Dictionary<IPAddress, int> _openByAddress = new();
    private readonly Dictionary<ulong, TConnection> _bySteamId = new();

    // Cancelled when the shutdown drain starts; from then on every admission is refused.
    private readonly CancellationTokenSource _drainStarted = new();
    private readonly int _maxRounds;
    private int _open;
    private int _runningRounds;

    public ConnectionRegistry(int maxConnections, int maxConnectionsPerAddress, int maxRounds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnections);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConnectionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRounds);
        _maxConnections = maxConnections;
        _maxConnectionsPerAddress = maxConnectionsPerAddress;
        _maxRounds = maxRounds;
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

    /// <summary>Rounds started and not yet ended.</summary>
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

    /// <summary>Reserves a place for a round; false when the cap is reached. Every true is answered by one <see cref="EndRound"/>.</summary>
    public bool TryStartRound()
    {
        lock (_gate)
        {
            if (_runningRounds >= _maxRounds)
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
        lock (_gate)
        {
            if (_runningRounds == 0)
            {
                throw new InvalidOperationException("EndRound was called with no round running.");
            }

            _runningRounds--;
        }
    }

    /// <summary>Counts the connection in; refusal is RankedErrorCodes.Busy over a cap, ServerShutdown while draining. IPv4-mapped addresses count as IPv4.</summary>
    /// <remarks>Disposing the admission, once the connection has ended, frees its place; a second dispose does nothing.</remarks>
    public bool TryAdmit(IPAddress address, [NotNullWhen(true)] out IDisposable? admission, [NotNullWhen(false)] out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress key = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        lock (_gate)
        {
            if (_drainStarted.IsCancellationRequested)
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
        ArgumentNullException.ThrowIfNull(connection);
        lock (_gate)
        {
            _bySteamId.TryGetValue(steamId, out TConnection? displaced);
            _bySteamId[steamId] = connection;
            return ReferenceEquals(displaced, connection) ? null : displaced;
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
