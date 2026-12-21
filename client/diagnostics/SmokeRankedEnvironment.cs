using System;
using System.Threading;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Offline sentinel for practice launches. Any attempt to open Ranked is observable after shutdown.</summary>
internal sealed class SmokeRankedEnvironment : IRankedEnvironment
{
    private int _configReads;
    private int _identityStarts;
    private int _connections;

    public int ConfigReads => Volatile.Read(ref _configReads);
    public int IdentityStarts => Volatile.Read(ref _identityStarts);
    public int Connections => Volatile.Read(ref _connections);

    public RankedConfig ReadConfig()
    {
        Interlocked.Increment(ref _configReads);
        throw new InvalidOperationException();
    }

    public IRankedIdentity StartIdentity()
    {
        Interlocked.Increment(ref _identityStarts);
        throw new InvalidOperationException();
    }

    public IRankedTransport CreateTransport(ISessionClock clock)
    {
        Interlocked.Increment(ref _connections);
        throw new InvalidOperationException();
    }
}
