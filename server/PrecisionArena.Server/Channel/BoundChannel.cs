using System;
using System.Threading;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// One established <see cref="ChannelSession"/> and its <see cref="ChannelDelivery"/>. The delivery isn't thread-safe,
/// so every use of it takes this channel's own lock. Under it only <see cref="TryFlush"/> takes another, its session's,
/// and never waits for it. A <see cref="PlayerConnection"/> may hold its own lock while it takes this one, never the
/// reverse.
/// </summary>
internal sealed class BoundChannel
{
    private readonly Lock _gate = new();
    private readonly ChannelDelivery _delivery = new();
    private PlayerConnection? _owner;

    public BoundChannel(ChannelSession session)
    {
        Session = session;
    }

    public ChannelSession Session { get; }

    /// <summary>The connection whose token this session redeemed: null until then, and set once, by the binder.</summary>
    public PlayerConnection? Owner
    {
        get => Volatile.Read(ref _owner);
        set => Volatile.Write(ref _owner, value);
    }

    /// <summary>How many of our messages the game has received in order.</summary>
    public uint AcknowledgedByPeer
    {
        get
        {
            lock (_gate)
            {
                return _delivery.AcknowledgedByPeer;
            }
        }
    }

    /// <summary>True once an enqueue was refused because the game had stopped acknowledging.</summary>
    public bool Overflowed
    {
        get
        {
            lock (_gate)
            {
                return _delivery.Overflowed;
            }
        }
    }

    public bool TryEnqueue(byte[] payload, out uint sequence)
    {
        lock (_gate)
        {
            return _delivery.TryEnqueue(payload, out sequence);
        }
    }

    /// <summary>On the session's thread, once per datagram: the delivery layer's reading of it.</summary>
    public ChannelReceipt Receive(ReadOnlySpan<byte> datagram, long arrivalUs)
    {
        lock (_gate)
        {
            return _delivery.Receive(datagram, arrivalUs);
        }
    }

    /// <summary>
    /// Sends the datagram the delivery layer has due at <paramref name="nowUs"/>, if any: new messages, a resend or an
    /// acknowledgement. The send happens outside this channel's lock; callers hold their connection's lock, so datagrams
    /// still leave in the order they were polled.
    /// </summary>
    public void Flush(long nowUs)
    {
        byte[]? datagram;
        lock (_gate)
        {
            datagram = _delivery.Poll(nowUs);
        }

        if (datagram is not null)
        {
            Session.Send(datagram);
        }
    }

    /// <summary>
    /// <see cref="Flush"/> for the scheduler's tick, which must never wait on one session. The delivery layer is polled
    /// only once the session's lock is held, so while a DTLS receive holds it nothing is polled or sent, and whatever was
    /// due goes on the next tick. Returns the count carried so far, which can trail the count enqueued.
    /// </summary>
    public uint TryFlush(long nowUs)
    {
        lock (_gate)
        {
            if (nowUs >= _delivery.NextPollUs)
            {
                Session.SendIfIdle(static due => due.Delivery.Poll(due.NowUs), (Delivery: _delivery, NowUs: nowUs));
            }

            return _delivery.Carried;
        }
    }
}
