using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.RankedBot;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// A bare round-channel client for driving the server message by message: a <see cref="ChannelLink"/> holding the
/// pin it was given, with its own <see cref="ChannelDelivery"/>, polled on a thread of its own every millisecond.
/// Pings are answered and skipped while <see cref="AutoPong"/> is on, and everything else waits for
/// <see cref="ReceiveAsync{T}"/>. Disposing it closes the socket without a DTLS close, as a game that quits would.
/// </summary>
public sealed class RawChannelClient : IAsyncDisposable
{
    public const string ServerClosed = "closed by the server";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly ChannelLink _link;
    private readonly StopwatchClock _clock;
    private readonly Lock _gate = new();
    private readonly Channel<Received> _inbox = Channel.CreateUnbounded<Received>();
    private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _poller;
    private volatile bool _acknowledge = true;
    private volatile bool _autoPong = true;
    private volatile bool _silent;
    private volatile bool _stopping;
    private int _disposed;

    // Guarded by _gate, which is also held across each send so datagrams leave in the order they were made.
    private readonly ChannelDelivery _delivery = new();
    private uint _acknowledgedSoFar;

    private RawChannelClient(ChannelLink link, StopwatchClock clock)
    {
        _link = link;
        _clock = clock;
        _poller = new Thread(PollLoop) { IsBackground = true, Name = "RawChannelClient poller" };
    }

    /// <summary>Default true. While false, nothing this client sends acknowledges more than it already had.</summary>
    public bool Acknowledge
    {
        get => _acknowledge;
        set => _acknowledge = value;
    }

    /// <summary>Default true: pings are answered and never reach <see cref="ReceiveAsync{T}"/>.</summary>
    public bool AutoPong
    {
        get => _autoPong;
        set => _autoPong = value;
    }

    /// <summary>While true nothing at all is sent: no messages, acknowledgements, pongs or raw bytes.</summary>
    public bool Silent
    {
        get => _silent;
        set => _silent = value;
    }

    /// <summary>Runs the DTLS handshake, checking the server's key against <paramref name="pin"/>, then starts receiving.</summary>
    public static async Task<RawChannelClient> ConnectAsync(string host, int port, string pin)
    {
        var clock = new StopwatchClock();
        using var timeout = new CancellationTokenSource(ConnectTimeout);
        var link = await ChannelLink.ConnectAsync(host, port, pin, clock, timeout.Token);
        var client = new RawChannelClient(link, clock);
        try
        {
            link.Start(client.OnDatagram, client.OnClosed);
            client._poller.Start();
        }
        catch
        {
            link.Dispose();
            throw;
        }

        return client;
    }

    /// <summary>Enqueues the message and sends it at once; it's repeated until the server acknowledges it.</summary>
    public Task SendAsync(RankedClientMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            EnqueueLocked(RankedCodec.Encode(message));
            FlushLocked(times: 1);
        }

        return Task.CompletedTask;
    }

    /// <summary>As <see cref="SendAsync"/>, but the first datagram that carries it goes out twice, as two DTLS records.</summary>
    public Task SendTwiceAsync(RankedClientMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            EnqueueLocked(RankedCodec.Encode(message));
            FlushLocked(times: 2);
        }

        return Task.CompletedTask;
    }

    /// <summary>Sends <paramref name="plaintext"/> through the link as one datagram, bypassing the delivery layer.</summary>
    public Task SendRawAsync(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        lock (_gate)
        {
            if (!_silent)
            {
                _link.Send(plaintext);
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>The next message, which must be a <typeparamref name="T"/>; anything else, a timeout or a close throws.</summary>
    public async Task<T> ReceiveAsync<T>(TimeSpan timeout) where T : RankedServerMessage
    {
        using var cancel = new CancellationTokenSource(timeout);
        Received received;
        try
        {
            received = await _inbox.Reader.ReadAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"no {typeof(T).Name} within {timeout} on the channel");
        }
        catch (ChannelClosedException)
        {
            string reason = _closed.Task.IsCompleted ? _closed.Task.Result : "disposed";
            if (reason != ServerClosed)
            {
                throw new IOException($"the channel ended ({reason}) before a {typeof(T).Name} arrived");
            }

            throw new InvalidOperationException($"the channel closed ({reason}) before a {typeof(T).Name} arrived");
        }

        if (received.Message is T message)
        {
            return message;
        }

        if (received.Message is null)
        {
            throw new InvalidDataException($"expected {typeof(T).Name}, but the server sent a bad message on the channel: {received.Error}");
        }

        throw new InvalidCastException($"expected {typeof(T).Name}, but received {received.Message.GetType().Name} on the channel");
    }

    /// <summary>Waits for the server to close the session or the link to fail, and returns the link's reason.</summary>
    public Task<string> WaitForCloseAsync(TimeSpan timeout) => _closed.Task.WaitAsync(timeout);

    /// <summary>Returns the link's close reason only if no messages or invalid datagrams remain to be read.</summary>
    public async Task<string> ReceiveCloseAsync(TimeSpan timeout)
    {
        string reason = await WaitForCloseAsync(timeout);
        if (_inbox.Reader.TryPeek(out var pending))
        {
            throw new InvalidDataException($"expected channel close, but received {pending.Message?.GetType().Name ?? pending.Error}");
        }

        return reason;
    }

    /// <summary>Stops polling and closes the socket; calling it again does nothing.</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return ValueTask.CompletedTask;
        }

        _stopping = true;
        if (_poller.IsAlive)
        {
            _poller.Join();
        }

        _link.Dispose();
        _inbox.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private void EnqueueLocked(byte[] payload)
    {
        if (!_delivery.TryEnqueue(payload, out _))
        {
            throw new InvalidOperationException($"{ChannelLimits.MaxUnacknowledged} messages are already unacknowledged");
        }
    }

    /// <summary>Sends whatever the delivery layer has due, <paramref name="times"/> times over.</summary>
    private void FlushLocked(int times)
    {
        if (_silent || _delivery.Poll(_clock.NowMicroseconds) is not { } datagram)
        {
            return;
        }

        var frame = ChannelFrame.Decode(datagram);
        if (_acknowledge)
        {
            _acknowledgedSoFar = frame.Acknowledged;
        }
        else if (frame.Messages.Count == 0)
        {
            return;
        }
        else
        {
            datagram = ChannelFrame.Encode(_acknowledgedSoFar, frame.Messages);
        }

        for (int i = 0; i < times; i++)
        {
            _link.Send(datagram);
        }
    }

    /// <summary>On the link's thread: hands the datagram to the delivery layer and its messages to the inbox.</summary>
    private void OnDatagram(byte[] datagram, long arrivalUs)
    {
        var received = new List<Received>();
        lock (_gate)
        {
            var receipt = _delivery.Receive(datagram, arrivalUs);
            if (!receipt.Ok)
            {
                received.Add(new Received(null, $"bad frame: {receipt.Error}"));
            }

            foreach (var delivered in receipt.Delivered)
            {
                var decoded = RankedCodec.DecodeServer(delivered.Payload);
                if (decoded.Message is PingMessage ping && _autoPong)
                {
                    EnqueueLocked(RankedCodec.Encode(new PongMessage { PingId = ping.PingId }));
                    continue;
                }

                received.Add(new Received(decoded.Message, decoded.Error));
            }

            FlushLocked(times: 1);
        }

        foreach (var message in received)
        {
            _inbox.Writer.TryWrite(message);
        }
    }

    private void OnClosed(string reason)
    {
        _closed.TrySetResult(reason);
        _inbox.Writer.TryComplete();
    }

    /// <summary>Resends and acknowledgements fall due between messages, so the delivery layer is polled every millisecond.</summary>
    private void PollLoop()
    {
        try
        {
            while (!_stopping)
            {
                lock (_gate)
                {
                    FlushLocked(times: 1);
                }

                Thread.Sleep(1);
            }
        }
        catch (Exception e)
        {
            _inbox.Writer.TryWrite(new Received(null, $"polling failed: {e.Message}"));
        }
    }

    private readonly record struct Received(RankedServerMessage? Message, string? Error);
}
