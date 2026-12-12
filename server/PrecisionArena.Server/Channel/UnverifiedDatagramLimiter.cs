using System;
using System.Collections.Generic;
using System.Net;

namespace PrecisionArena.Server;

/// <summary>
/// Caps how many datagrams per second one address may hand to the DTLS cookie exchange, the one step an unauthenticated
/// sender can make the listener thread pay for. Only the listener thread calls it, so it takes no lock.
/// </summary>
public sealed class UnverifiedDatagramLimiter
{
    public const int MaxTrackedAddresses = 1024;

    private const long WindowUs = 1_000_000;

    private readonly int _maxPerAddressPerSecond;
    private readonly Dictionary<IPAddress, Window> _windows = [];

    public UnverifiedDatagramLimiter(int maxPerAddressPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPerAddressPerSecond);
        _maxPerAddressPerSecond = maxPerAddressPerSecond;
    }

    /// <summary>
    /// Fixed one-second windows per address, each opening at the address's first datagram. When the table is full, entries
    /// whose window has ended are pruned; if it's still full, a new address is refused.
    /// </summary>
    public bool TryCount(IPAddress address, long nowUs)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (_windows.TryGetValue(address, out var window))
        {
            if (nowUs - window.StartUs >= WindowUs)
            {
                window = new Window(nowUs, 0);
            }

            if (window.Count >= _maxPerAddressPerSecond)
            {
                _windows[address] = window;
                return false;
            }

            _windows[address] = window with { Count = window.Count + 1 };
            return true;
        }

        if (_windows.Count >= MaxTrackedAddresses)
        {
            Prune(nowUs);
            if (_windows.Count >= MaxTrackedAddresses)
            {
                return false;
            }
        }

        _windows[address] = new Window(nowUs, 1);
        return true;
    }

    private void Prune(long nowUs)
    {
        List<IPAddress>? ended = null;
        foreach (var (address, window) in _windows)
        {
            if (nowUs - window.StartUs >= WindowUs)
            {
                (ended ??= []).Add(address);
            }
        }

        if (ended is null)
        {
            return;
        }

        foreach (var address in ended)
        {
            _windows.Remove(address);
        }
    }

    private readonly record struct Window(long StartUs, int Count);
}
