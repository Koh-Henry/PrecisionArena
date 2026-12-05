using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// Turns established channel sessions into channels of signed-in connections. Every session gets a
/// <see cref="BoundChannel"/>; its first message must be <c>bind</c> with a token the connection hasn't spent, and the
/// connection must take it, or the session is closed. A session still unbound
/// <see cref="RankedServerOptions.ChannelSwitchWindowMs"/> after its handshake is closed on the scheduler's tick, so a
/// game that vanished or relaunched never holds its listener slots for long. Sessions are keyed by object, never by
/// endpoint: a new handshake from the same endpoint replaces a session, and the two are reported on different threads.
/// </summary>
/// <remarks>
/// The listener calls in on each session's own thread, the scheduler on its own. This class's lock guards only its own
/// maps and is never held while calling a connection or a session, so it orders with no other lock.
/// </remarks>
internal sealed class ChannelBinder : IChannelSessionSink, ITickable
{
    /// <summary>Why the binder closed a session: its first message wasn't a bind the server could accept.</summary>
    public const string RefusedReason = "refused";

    /// <summary>Why the binder closed a session: no bind within the switch window.</summary>
    public const string UnboundReason = "unbound";

    private readonly ChannelTokens<PlayerConnection> _tokens;
    private readonly long _switchWindowUs;
    private readonly ILogger<ChannelBinder> _logger;
    private readonly Lock _gate = new();

    // Guarded by _gate. Every established session, and those of them still waiting for their bind.
    private readonly Dictionary<ChannelSession, BoundChannel> _channels = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<BoundChannel> _unbound = new(ReferenceEqualityComparer.Instance);

    public ChannelBinder(ChannelTokens<PlayerConnection> tokens, RankedServerOptions options, ILogger<ChannelBinder> logger)
    {
        _tokens = tokens;
        _switchWindowUs = options.ChannelSwitchWindowMs * 1000L;
        _logger = logger;
    }

    public void OnEstablished(ChannelSession session)
    {
        var channel = new BoundChannel(session);
        lock (_gate)
        {
            _channels.Add(session, channel);
            _unbound.Add(channel);
        }
    }

    public void OnDatagram(ChannelSession session, byte[] datagram, long arrivalUs)
    {
        BoundChannel? channel;
        lock (_gate)
        {
            _channels.TryGetValue(session, out channel);
        }

        if (channel is null)
        {
            return;
        }

        // The receipt is taken under the channel's lock and handed on once it's released: a connection may lock a
        // channel under its own lock, never the reverse.
        ChannelReceipt receipt = channel.Receive(datagram, arrivalUs);
        if (channel.Owner is { } owner)
        {
            owner.OnChannelReceipt(channel, receipt);
            return;
        }

        Bind(channel, receipt);
    }

    public void OnClosed(ChannelSession session, string reason)
    {
        BoundChannel? channel;
        lock (_gate)
        {
            if (_channels.Remove(session, out channel))
            {
                _unbound.Remove(channel);
            }
        }

        channel?.Owner?.OnChannelClosed(channel, reason);
    }

    /// <summary>Closes the sessions that have waited longer than the switch window for their bind.</summary>
    public void OnTick(long nowUs)
    {
        List<BoundChannel>? expired = null;
        lock (_gate)
        {
            foreach (var channel in _unbound)
            {
                if (nowUs - channel.Session.EstablishedUs > _switchWindowUs)
                {
                    (expired ??= []).Add(channel);
                }
            }

            if (expired is null)
            {
                return;
            }

            _unbound.ExceptWith(expired);
        }

        foreach (var channel in expired)
        {
            _logger.LogInformation("Round channel session {Remote} sent no bind in time", channel.Session.Remote);
            channel.Session.Close(UnboundReason);
        }
    }

    /// <summary>
    /// On the session's thread, for a session no connection owns yet. Whichever of this and the sweep takes the channel
    /// out of the unbound set decides it, so a session is never bound after being closed as unbound.
    /// </summary>
    private void Bind(BoundChannel channel, ChannelReceipt receipt)
    {
        if (receipt.Ok && receipt.Delivered.Count == 0)
        {
            // Nothing delivered yet: an empty datagram, or one held until a gap fills.
            return;
        }

        lock (_gate)
        {
            if (!_unbound.Remove(channel))
            {
                // Already refused or swept; its close is on its way.
                return;
            }
        }

        if (Refusal(channel, receipt, out var owner) is { } refusal)
        {
            // Never the token: it would let a reader of the log bind.
            _logger.LogInformation("Round channel session {Remote} was refused: {Refusal}", channel.Session.Remote, refusal);
            channel.Session.Close(RefusedReason);
            return;
        }

        channel.Owner = owner;
        if (receipt.Delivered.Count > 1)
        {
            // Anything that rode in with the bind is the connection's to judge.
            owner!.OnChannelReceipt(channel, receipt with { Delivered = receipt.Delivered.Skip(1).ToList(), AcknowledgementAdvanced = false });
        }
    }

    /// <summary>Null, with the owner, once the bind is accepted and attached; otherwise why not.</summary>
    private string? Refusal(BoundChannel channel, ChannelReceipt receipt, out PlayerConnection? owner)
    {
        owner = null;
        if (!receipt.Ok)
        {
            return $"a malformed frame before bind: {receipt.Error}";
        }

        ChannelDelivered first = receipt.Delivered[0];
        var decoded = RankedCodec.DecodeClient(first.Payload);
        if (decoded.Message is not BindMessage bind)
        {
            return decoded.Ok ? "the first message was not bind" : $"a malformed first message: {decoded.Error}";
        }

        if (!_tokens.TryRedeem(bind.Token, first.ArrivalUs, out owner))
        {
            return "the token is unknown, spent or expired";
        }

        if (!owner.AttachChannel(channel))
        {
            owner = null;
            return "the connection can't take a channel now";
        }

        return null;
    }
}
