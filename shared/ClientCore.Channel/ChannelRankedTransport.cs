using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>Where the game stands with the server's round channel.</summary>
public enum ChannelState
{
    /// <summary>No <c>channelOffer</c> yet, or the server offers none: everything goes over WSS.</summary>
    None,

    /// <summary>An offer arrived: the link is connecting or <c>bind</c> waits for <c>bound</c>. Round messages are held.</summary>
    Attempting,

    /// <summary><c>bound</c> arrived: round messages and pongs go on the channel.</summary>
    Bound,

    /// <summary>
    /// The channel failed or didn't bind in time, or was declined because a round message had already gone over WSS:
    /// everything goes over WSS, for good.
    /// </summary>
    GaveUp,

    /// <summary>The bound channel closed cleanly. Play has stopped while WSS delivers the final error or closes.</summary>
    Closing,
}

/// <param name="GiveUpMs">How long after <c>channelOffer</c> the game waits for <c>bound</c> before it stays on WSS.</param>
public sealed record ChannelTransportOptions(int GiveUpMs = ChannelLimits.GiveUpMs);

/// <summary>
/// The game's ranked transport: WSS, and the UDP round channel once the server offers one. <c>channelOffer</c> and
/// <c>bound</c> are handled here and never raised. Round messages (<c>startRound</c>, <c>shot</c>, <c>stopRound</c>)
/// are held while the channel is tried, go on it once bound and over WSS otherwise; pongs go on the channel once bound
/// and over WSS at once otherwise, so they are never held. Everything else, including leaderboard traffic, stays on WSS.
/// An offer that comes after a round message has already gone over WSS is declined, so later messages are never held.
/// </summary>
/// <remarks>
/// <para>
/// Threads: the caller of <see cref="SendAsync"/>, WSS's receive task, the connect task, the give-up timer, the link's
/// receive thread and the pump thread. <c>_gate</c> guards the state, the held messages and the delivery layer, which
/// isn't thread-safe. It is a leaf: under it nothing runs but the delivery layer, the queue, the codec, and the creation
/// of the give-up timer and the pump thread. WSS and the link are called, and <see cref="Received"/> and
/// <see cref="Closed"/> raised, only once it's released.
/// </para>
/// <para>
/// Round messages stay in order on whichever path they take: while the channel is tried they queue in <c>_held</c>; on
/// <c>bound</c> they move into the delivery layer under the same lock that routes the next one; on a give-up one task
/// sends them over WSS, and later round messages queue behind them until the queue has emptied.
/// </para>
/// <para>
/// The pump thread alone polls the delivery layer and sends what it returns, so datagrams leave in the order they were
/// made. It never sleeps a fixed time: it waits on <c>_wake</c>, which every enqueue and every received datagram
/// signal, for at most the time until <see cref="ChannelDelivery.NextPollUs"/>, capped at 100 ms.
/// </para>
/// <para>
/// The server switches to the channel when the game acknowledges <c>bound</c>. The acknowledgement exists only once
/// <c>bound</c> has been received under <c>_gate</c>, which is also when the state becomes <see cref="ChannelState.Bound"/>;
/// a give-up stops receiving first and then disposes the link, so a <c>bound</c> that comes later is never acknowledged.
/// The give-up time is a deadline on the session clock, and the timer only its trigger: a timer callback can run late
/// on a busy thread pool, so a link that connects, or a datagram that arrives, after the deadline is given up at once.
/// </para>
/// </remarks>
public sealed class ChannelRankedTransport : IRankedTransport
{
    private const int MaxPumpWaitMs = 100;
    private const int FinalControlWaitMs = 2_000;
    private const string PinMismatchReason = "channel: the server's certificate does not match its pin";
    private const string OverflowReason = "too many unacknowledged messages";

    private readonly ISessionClock _clock;
    private readonly ChannelTransportOptions _options;
    private readonly WebSocketRankedTransport _wss;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _attempt = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Lock _gate = new();

    // Guarded by _gate.
    private readonly ChannelDelivery _delivery = new();
    private readonly Queue<RankedClientMessage> _held = new();
    private RankedServerEndpoint? _endpoint;
    private ChannelState _state;
    private ChannelLink? _link;
    private Thread? _pump;
    private Timer? _deadline;
    private long _giveUpAtUs;
    private bool _draining;
    private bool _roundSentOverWss;
    private bool _ended;

    private int _closedRaised;
    private int _disposed;

    private enum Route { Wss, Channel, Held, Overflowed, Dropped }

    public ChannelRankedTransport(ISessionClock clock, ChannelTransportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _options = options ?? new ChannelTransportOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(_options.GiveUpMs);
        _wss = new WebSocketRankedTransport(clock);
        _wss.Received += OnWssReceived;
        _wss.Closed += OnWssClosed;
    }

    /// <summary>Raised on WSS's receive task or the link's receive thread, with the receipt time from the session clock.</summary>
    public event Action<RankedServerMessage, long>? Received;

    /// <summary>Raised once, with the reason, when the connection ends; never after <see cref="Dispose"/>.</summary>
    public event Action<string>? Closed;

    public RankedTransportFailure Failure { get; private set; }

    public ChannelState ChannelState
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Connects WSS only. The channel is tried when the server offers it.</summary>
    public async Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        lock (_gate)
        {
            if (_endpoint is not null)
            {
                throw new InvalidOperationException("The transport is already connected.");
            }

            _endpoint = endpoint;
        }

        await _wss.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Never waits on the channel: a message for it is queued and the call returns at once.</summary>
    public Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        bool round = message is StartRoundMessage or ShotMessage or StopRoundMessage;
        Route route;
        lock (_gate)
        {
            route = RouteLocked(message, round);
        }

        switch (route)
        {
            case Route.Wss:
                return _wss.SendAsync(message, cancellationToken);
            case Route.Channel:
                Signal();
                break;
            case Route.Overflowed:
                Close("channel lost: " + OverflowReason);
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>Silent, as WSS is: whoever disposed the transport already knows the connection is over.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Also silence a control timeout that has already started tearing the transport down.
        Interlocked.Exchange(ref _closedRaised, 1);
        ChannelLink? link;
        Thread? pump;
        Timer? timer;
        lock (_gate)
        {
            _ended = true;
            link = _link;
            _link = null;
            pump = _pump;
            timer = TakeDeadlineLocked();
            _held.Clear();
        }

        timer?.Dispose();
        _attempt.Cancel();
        _lifetime.Cancel();
        _wss.Received -= OnWssReceived;
        _wss.Closed -= OnWssClosed;
        _wss.Dispose();
        link?.Dispose();
        Signal();

        // The pump raises Closed only if it failed, and then returns as soon as the handlers do; once it has finished,
        // nothing waits on _wake.
        if (pump is not null && pump != Thread.CurrentThread)
        {
            pump.Join();
        }

        _wake.Dispose();
    }

    /// <summary>Where a message goes. A channel message is queued here, under the lock.</summary>
    private Route RouteLocked(RankedClientMessage message, bool round)
    {
        if (_ended || _state == ChannelState.Closing)
        {
            return Route.Dropped;
        }

        if (!round && message is not PongMessage)
        {
            return Route.Wss;
        }

        if (_state == ChannelState.Bound)
        {
            return _delivery.TryEnqueue(RankedCodec.Encode(message), out _) ? Route.Channel : Route.Overflowed;
        }

        if (round && (_state == ChannelState.Attempting || _draining))
        {
            // While the channel is tried, and after a give-up until the held messages have gone over WSS.
            _held.Enqueue(message);
            return Route.Held;
        }

        if (round && _state == ChannelState.None)
        {
            // A round under way on WSS before the offer: an offer now is declined, or its messages would be held.
            _roundSentOverWss = true;
        }

        return Route.Wss;
    }

    private void OnWssReceived(RankedServerMessage message, long receiptUs)
    {
        lock (_gate)
        {
            if (_ended || (_state == ChannelState.Closing && message is not ServerErrorMessage))
            {
                return;
            }
        }

        if (message is ChannelOfferMessage offer)
        {
            OnOffer(offer, receiptUs);
            return;
        }

        Received?.Invoke(message, receiptUs);
    }

    // WSS has ended on its own and may still be sending its close frame, so it's left for Dispose.
    private void OnWssClosed(string reason) => Close(reason, disposeWss: false);

    /// <summary>
    /// On WSS's receive task: tries the channel, holding round messages until it binds or is given up. Once a round
    /// message has gone over WSS the offer is declined instead: the state goes straight to <see cref="ChannelState.GaveUp"/>.
    /// </summary>
    private void OnOffer(ChannelOfferMessage offer, long receiptUs)
    {
        RankedServerEndpoint endpoint;
        lock (_gate)
        {
            if (_ended || _state != ChannelState.None || _endpoint is null)
            {
                return;
            }

            if (_roundSentOverWss)
            {
                // The round already runs over WSS, where the rest of its messages must follow at once; the server would
                // refuse the bind mid-round anyway, and the token is single use. No attempt and no link.
                _state = ChannelState.GaveUp;
                return;
            }

            endpoint = _endpoint;
            _state = ChannelState.Attempting;
            _delivery.TryEnqueue(RankedCodec.Encode(new BindMessage { Token = offer.Token }), out _);

            // From the offer's receipt, not from now.
            _giveUpAtUs = receiptUs + _options.GiveUpMs * 1000L;
            _deadline = new Timer(_ => OnGiveUpTimer(), null, MsUntil(_giveUpAtUs), Timeout.Infinite);
        }

        var token = _attempt.Token;
        _ = Task.Run(() => ConnectChannelAsync(endpoint.Host, offer.Port, endpoint.CertificatePin, token), CancellationToken.None);
    }

    private async Task ConnectChannelAsync(string host, int port, string pin, CancellationToken cancellationToken)
    {
        ChannelLink link;
        try
        {
            link = await ChannelLink.ConnectAsync(host, port, pin, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelPinMismatchException)
        {
            // Not the server it claims to be: there's no falling back to WSS.
            Close(PinMismatchReason, failure: RankedTransportFailure.PinMismatch);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Given up, closed or disposed.
            return;
        }
        catch (Exception)
        {
            GiveUp();
            return;
        }

        bool current;
        bool late;
        lock (_gate)
        {
            current = !_ended && _state == ChannelState.Attempting;
            late = current && _clock.NowMicroseconds >= _giveUpAtUs;
            if (current && !late)
            {
                _link = link;
                _pump = new Thread(() => Pump(link)) { IsBackground = true, Name = "ChannelRankedTransport pump" };
                _pump.Start();
            }
        }

        if (!current || late)
        {
            // Given up or closed meanwhile, or connected after the give-up time with the timer still on its way: either
            // way bind never goes out.
            link.Dispose();
            if (late)
            {
                GiveUp();
            }

            return;
        }

        try
        {
            link.Start((datagram, arrivalUs) => OnDatagram(link, datagram, arrivalUs), reason => OnLinkFailed(link, reason));
        }
        catch (ObjectDisposedException)
        {
            // Given up or closed between publishing the link and starting it; whoever did that disposed it.
        }
    }

    /// <summary>
    /// On the link's receive thread. The first <c>bound</c> while attempting makes the state <see cref="ChannelState.Bound"/>
    /// and queues the held messages behind the <c>bind</c>; other valid messages are raised with their arrival time. While
    /// attempting, a datagram that arrived after the give-up time is a give-up.
    /// </summary>
    private void OnDatagram(ChannelLink link, byte[] datagram, long arrivalUs)
    {
        List<(RankedServerMessage Message, long ArrivalUs)>? delivered = null;
        string? failure = null;
        lock (_gate)
        {
            if (_ended || !ReferenceEquals(_link, link))
            {
                return;
            }

            if (_state == ChannelState.Attempting && arrivalUs >= _giveUpAtUs)
            {
                // After the give-up time, with the timer still on its way: not received, so a bound in it is never acknowledged.
                failure = "nothing bound in time";
            }
            else
            {
                failure = ReceiveLocked(datagram, arrivalUs, ref delivered);
            }
        }

        // An acknowledgement may be due, and the held messages may have just been queued.
        Signal();
        if (delivered is not null)
        {
            foreach (var (message, messageArrivalUs) in delivered)
            {
                Received?.Invoke(message, messageArrivalUs);
            }
        }

        if (failure is not null)
        {
            OnLinkFailed(link, failure);
        }
    }

    /// <summary>
    /// Hands the datagram to the delivery layer and decodes what it delivers into <paramref name="delivered"/>, all but
    /// <c>bound</c>. A lobby reply here is a protocol error. Returns why the channel failed, or null.
    /// </summary>
    private string? ReceiveLocked(byte[] datagram, long arrivalUs, ref List<(RankedServerMessage Message, long ArrivalUs)>? delivered)
    {
        var receipt = _delivery.Receive(datagram, arrivalUs);
        if (!receipt.Ok)
        {
            return "malformed frame: " + receipt.Error;
        }

        foreach (var message in receipt.Delivered)
        {
            var decoded = RankedCodec.DecodeServer(message.Payload);
            if (!decoded.Ok)
            {
                return "malformed message: " + decoded.Error;
            }

            if (decoded.Message is LeaderboardPageMessage or LeaderboardBusyMessage)
            {
                return "leaderboard replies require WSS";
            }

            if (decoded.Message is BoundMessage)
            {
                if (_state == ChannelState.Attempting && !BindLocked())
                {
                    return OverflowReason;
                }

                continue;
            }

            (delivered ??= []).Add((decoded.Message!, message.ArrivalUs));
        }

        return null;
    }

    /// <summary>The state becomes Bound and the held messages are queued on the channel, in order. False on an overflow.</summary>
    private bool BindLocked()
    {
        _state = ChannelState.Bound;
        TakeDeadlineLocked()?.Dispose();
        while (_held.TryDequeue(out var message))
        {
            if (!_delivery.TryEnqueue(RankedCodec.Encode(message), out _))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Only an orderly close of a bound channel can leave a final WSS error in flight.</summary>
    private void OnLinkFailed(ChannelLink link, string reason)
    {
        ChannelState state;
        lock (_gate)
        {
            if (_ended || !ReferenceEquals(_link, link))
            {
                return;
            }

            if (_state == ChannelState.Bound && reason == ChannelLink.ServerClosed)
            {
                // The server flushes the result and closes DTLS before posting its WSS error. Stop
                // the pump and all sends now, but let the control socket finish its receive loop.
                _state = ChannelState.Closing;
                _link = null;
                _deadline = new Timer(_ => Close("channel lost: " + reason), null, FinalControlWaitMs, Timeout.Infinite);
            }

            state = _state;
        }

        if (state == ChannelState.Closing)
        {
            link.Dispose();
            Signal();
        }
        else if (state == ChannelState.Bound)
        {
            Close("channel lost: " + reason);
        }
        else
        {
            GiveUp();
        }
    }

    /// <summary>
    /// Timers run on the system tick, which on Windows can lag the session clock by a timer interval, so one may fire
    /// that much early; it is then re-armed for what's left, and the channel is never given up before its time.
    /// </summary>
    private void OnGiveUpTimer()
    {
        lock (_gate)
        {
            if (_ended || _state != ChannelState.Attempting || _deadline is not { } timer)
            {
                return;
            }

            long dueMs = MsUntil(_giveUpAtUs);
            if (dueMs > 0)
            {
                timer.Change(dueMs, Timeout.Infinite);
                return;
            }
        }

        GiveUp();
    }

    /// <summary>Whole milliseconds from now until <paramref name="atUs"/> on the session clock, rounded up; 0 once it has passed.</summary>
    private long MsUntil(long atUs) => Math.Max(0, (atUs - _clock.NowMicroseconds + 999) / 1000);

    /// <summary>
    /// While attempting: stops receiving on the channel, disposes the link so a late <c>bound</c> is never acknowledged,
    /// and sends the held messages over WSS, in order. Every later round message queues behind them until they've gone.
    /// </summary>
    private void GiveUp()
    {
        ChannelLink? link;
        Timer? timer;
        bool drain;
        lock (_gate)
        {
            if (_ended || _state != ChannelState.Attempting)
            {
                return;
            }

            _state = ChannelState.GaveUp;
            link = _link;
            _link = null;
            timer = TakeDeadlineLocked();
            drain = _draining = _held.Count > 0;
        }

        timer?.Dispose();
        _attempt.Cancel();
        link?.Dispose();
        Signal();
        if (drain)
        {
            _ = Task.Run(DrainHeldAsync, CancellationToken.None);
        }
    }

    private async Task DrainHeldAsync()
    {
        try
        {
            while (true)
            {
                RankedClientMessage? message;
                lock (_gate)
                {
                    if (_ended || !_held.TryDequeue(out message))
                    {
                        _draining = false;
                        return;
                    }
                }

                await _wss.SendAsync(message, _lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Close("send failed: " + e.Message);
        }
    }

    /// <summary>Ends the transport: both paths are torn down, nothing more is sent, and <see cref="Closed"/> is raised once.</summary>
    private void Close(string reason, bool disposeWss = true, RankedTransportFailure failure = RankedTransportFailure.None)
    {
        ChannelLink? link;
        Timer? timer;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            Failure = failure;
            _ended = true;
            link = _link;
            _link = null;
            timer = TakeDeadlineLocked();
            _held.Clear();
        }

        timer?.Dispose();
        _attempt.Cancel();
        if (disposeWss)
        {
            _wss.Dispose();
        }

        link?.Dispose();
        Signal();
        if (Interlocked.Exchange(ref _closedRaised, 1) == 0)
        {
            Closed?.Invoke(reason);
        }
    }

    /// <summary>
    /// The pump: polls the delivery layer, sends what it returns, and waits for a signal or the next poll time. It ends
    /// once its link is no longer the transport's.
    /// </summary>
    private void Pump(ChannelLink link)
    {
        try
        {
            while (true)
            {
                byte[]? datagram;
                int waitMs;
                lock (_gate)
                {
                    if (_ended || !ReferenceEquals(_link, link))
                    {
                        return;
                    }

                    long nowUs = _clock.NowMicroseconds;
                    datagram = _delivery.Poll(nowUs);
                    waitMs = WaitMs(_delivery.NextPollUs, nowUs);
                }

                if (datagram is not null)
                {
                    link.Send(datagram);
                }

                if (waitMs > 0)
                {
                    _wake.WaitOne(waitMs);
                }
            }
        }
        catch (Exception e)
        {
            // Not expected (the link reports its own failures), but a throw here would take the game down with it.
            OnLinkFailed(link, "sending failed: " + e.Message);
        }
    }

    /// <summary>Until the next poll is due, rounded up to whole milliseconds and capped; 0 when it is due now.</summary>
    private static int WaitMs(long nextPollUs, long nowUs)
    {
        // First, so long.MinValue (send now) never reaches the subtraction, where it would wrap.
        if (nextPollUs <= nowUs)
        {
            return 0;
        }

        return nextPollUs == long.MaxValue ? MaxPumpWaitMs : (int)Math.Min(MaxPumpWaitMs, (nextPollUs - nowUs + 999) / 1000);
    }

    private Timer? TakeDeadlineLocked()
    {
        var timer = _deadline;
        _deadline = null;
        return timer;
    }

    private void Signal()
    {
        try
        {
            _wake.Set();
        }
        catch (ObjectDisposedException)
        {
            // Disposed, and the pump has finished.
        }
    }
}
