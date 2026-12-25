using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

namespace PrecisionArena.Server;

/// <summary>Counts open TCP connections for one listener, including handshakes and upgraded sockets.</summary>
internal sealed class TcpAdmission(int maximum, int perAddress)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<IPAddress, int> _openByAddress = new();
    private int _open;

    public IDisposable? TryAcquire(IPAddress? peer)
    {
        lock (_gate)
        {
            IPAddress key = peer ?? IPAddress.None;
            if (key.IsIPv4MappedToIPv6)
            {
                key = key.MapToIPv4();
            }

            int fromAddress = _openByAddress.GetValueOrDefault(key);
            if (_open >= maximum || fromAddress >= perAddress)
            {
                return null;
            }

            _open++;
            _openByAddress[key] = fromAddress + 1;
            return new Lease(this, key);
        }
    }

    private void Release(IPAddress key)
    {
        lock (_gate)
        {
            _open--;
            if (--_openByAddress[key] == 0)
            {
                _openByAddress.Remove(key);
            }
        }
    }

    private sealed class Lease(TcpAdmission owner, IPAddress key) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(key);
            }
        }
    }
}
