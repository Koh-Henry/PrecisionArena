using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>Records what a <see cref="ChannelListener"/> reports, for tests to wait on and inspect. Each property is a snapshot.</summary>
public sealed class RecordingChannelSink : IChannelSessionSink
{
    private readonly Lock _gate = new();
    private readonly List<ChannelSession> _established = [];
    private readonly List<(ChannelSession Session, byte[] Datagram, long ArrivalUs)> _datagrams = [];
    private readonly List<(ChannelSession Session, string Reason)> _closed = [];

    public IReadOnlyList<ChannelSession> Established
    {
        get
        {
            lock (_gate)
            {
                return [.. _established];
            }
        }
    }

    public IReadOnlyList<(ChannelSession Session, byte[] Datagram, long ArrivalUs)> Datagrams
    {
        get
        {
            lock (_gate)
            {
                return [.. _datagrams];
            }
        }
    }

    public IReadOnlyList<(ChannelSession Session, string Reason)> Closed
    {
        get
        {
            lock (_gate)
            {
                return [.. _closed];
            }
        }
    }

    public void OnEstablished(ChannelSession session)
    {
        lock (_gate)
        {
            _established.Add(session);
        }
    }

    public void OnDatagram(ChannelSession session, byte[] datagram, long arrivalUs)
    {
        lock (_gate)
        {
            _datagrams.Add((session, datagram, arrivalUs));
        }
    }

    public void OnClosed(ChannelSession session, string reason)
    {
        lock (_gate)
        {
            _closed.Add((session, reason));
        }
    }

    /// <summary>Polls <paramref name="condition"/> until it holds; throws <see cref="TimeoutException"/> if it doesn't within <paramref name="timeout"/>.</summary>
    public async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > timeout)
            {
                throw new TimeoutException($"The condition did not hold within {timeout}.");
            }

            await Task.Delay(5).ConfigureAwait(false);
        }
    }
}
