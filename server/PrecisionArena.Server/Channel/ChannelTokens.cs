using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Threading;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// The single-use tokens that bind a round channel to the connection it was offered to. Each owner holds at most one
/// token: issuing again replaces it. A token redeems once, within <see cref="ValidityUs"/> of its issue, and never once
/// its owner is revoked. Times are <see cref="ServerClock"/> microseconds. Thread-safe.
/// </summary>
public sealed class ChannelTokens<TOwner> where TOwner : class
{
    /// <summary>How long a token stays redeemable after its issue: 10 s.</summary>
    public const long ValidityUs = 10_000_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (TOwner Owner, long IssuedUs)> _byToken = new(StringComparer.Ordinal);
    private readonly Dictionary<TOwner, string> _byOwner = new(ReferenceEqualityComparer.Instance);

    /// <summary>A fresh token for <paramref name="owner"/>: <see cref="ChannelLimits.TokenBytes"/> random bytes as lowercase hex.</summary>
    public string Issue(TOwner owner, long nowUs)
    {
        ArgumentNullException.ThrowIfNull(owner);
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(ChannelLimits.TokenBytes));
        lock (_gate)
        {
            if (_byOwner.Remove(owner, out string? earlier))
            {
                _byToken.Remove(earlier);
            }

            _byToken.Add(token, (owner, nowUs));
            _byOwner.Add(owner, token);
        }

        return token;
    }

    /// <summary>Spends the token: true, with its owner, only the first time and only while it's valid.</summary>
    public bool TryRedeem(string token, long nowUs, [NotNullWhen(true)] out TOwner? owner)
    {
        ArgumentNullException.ThrowIfNull(token);
        lock (_gate)
        {
            if (!_byToken.Remove(token, out var issued))
            {
                owner = null;
                return false;
            }

            _byOwner.Remove(issued.Owner);
            if (nowUs - issued.IssuedUs > ValidityUs)
            {
                owner = null;
                return false;
            }

            owner = issued.Owner;
            return true;
        }
    }

    /// <summary>Drops the owner's token, if it still holds one: the connection has closed.</summary>
    public void Revoke(TOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_gate)
        {
            if (_byOwner.Remove(owner, out string? token))
            {
                _byToken.Remove(token);
            }
        }
    }
}
