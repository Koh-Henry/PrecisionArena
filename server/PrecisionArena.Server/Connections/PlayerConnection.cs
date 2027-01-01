using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>
/// One player's WebSocket, their round channel once bound, and their active round. Every piece of state, the round
/// included, is guarded by <see cref="_gate"/>, which the receive loop, the verification, the scheduler's
/// <see cref="OnTick"/> and the channel session's thread all take; it is never held across an await. WSS frames go out
/// through the <see cref="Outbox"/>, which the <see cref="SocketPump"/>'s send loop drains to the socket one at a time;
/// once switched, round messages and pings go on the channel instead (see <see cref="PostLocked"/>).
/// </summary>
/// <remarks>
/// <see cref="_gate"/> may be held while a <see cref="BoundChannel"/>'s own lock is taken or its session sends, never
/// the reverse: the session's thread reads each datagram under the channel's lock, releases it, and only then calls
/// <see cref="OnChannelReceipt"/>. The same goes for the <see cref="ConnectionRegistry{TConnection}"/>, whose lock calls
/// nothing: its drain tokens call in here with that lock released. No thread ever holds two connections'
/// <see cref="_gate"/>: a connection a sign-in displaces is told only once the new connection's lock is released.
/// </remarks>
internal sealed partial class PlayerConnection : ITickable, IFrameSink
{
    private const string ChannelDetachedReason = "detached";
    private const string ConnectionClosedReason = "the connection closed";
    private const string MalformedMessage = "malformed message";

    /// <summary>A ping unanswered this long is forgotten, so a client that skips pongs can't grow the map without bound.</summary>
    private const long PingStaleUs = 10_000_000;

    /// <summary>How long after a round's end a draining connection waits for the game to acknowledge the result on the channel.</summary>
    private const long ResultGraceUs = 2_000_000;

    private static readonly TimingRules Timing = TimingRules.V1;
    private static readonly string ServerVersion =
        typeof(PlayerConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly SocketPump _pump;
    private readonly RankedServerOptions _options;
    private readonly IIdentityVerifier _verifier;
    private readonly IRoundStore _store;
    private readonly RankedWriter _writer;
    private readonly RoundStartLimiter _startLimiter;
    private readonly StoreWatch? _watch;
    private readonly RoundScheduler _scheduler;
    private readonly ConnectionRegistry<PlayerConnection> _registry;
    private readonly ServerStats _stats;
    private readonly IBlockList _blockList;
    private readonly ChannelTokens<PlayerConnection>? _channelTokens;
    private readonly int _channelPort;
    private readonly ILogger<PlayerConnection> _logger;
    private readonly Outbox _outbox;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource<CloseDelivery> _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _openedUs = ServerClock.NowUs;
    private CancellationToken _aborted;

    // Guarded by _gate.
    private ConnectionState _state = ConnectionState.AwaitingHello;
    private ulong? _steamId;
    private ClientClaims? _claims;
    private IDisposable? _identitySession;
    private string? _withdrawnWhileVerifying;
    private Task? _verification;
    private readonly RttEstimator _rtt = new(Timing.PingWindow);
    private readonly Dictionary<long, long> _pingsInFlight = new();
    private long _nextPingId;
    private long _oldestPingId;
    private long _nextPingUs;
    private long _lastPongUs;
    private RankedRound? _round;
    private bool _holdsRoundPlace;
    private int _shotsInRound;
    private bool _draining;

    // Set once a round has ended on the channel during the drain: its roundEnded's sequence there, and when to stop waiting
    // for the game to acknowledge it.
    private uint? _resultSequence;
    private long _resultDeadlineUs;
    private readonly MessageRateLimiter _rate;
    private WebSocketCloseStatus _closeStatus;
    private string _closeReason = "";

    // Guarded by _gate. The channel is attached once its bind is accepted, and switched to once the game acknowledges
    // bound; until then the connection runs on WSS and can let the channel go.
    private long _offerUs;
    private BoundChannel? _channel;
    private uint _boundSequence;
    private bool _switched;

    /// <summary>
    /// <paramref name="channelTokens"/> is null when the channel is disabled; otherwise <paramref name="channelPort"/> is
    /// the UDP port <c>channelOffer</c> names.
    /// </summary>
    public PlayerConnection(
        WebSocket socket,
        RankedServerOptions options,
        IIdentityVerifier verifier,
        IRoundStore store,
        RankedWriter writer,
        RoundStartLimiter startLimiter,
        StoreWatch? watch,
        RoundScheduler scheduler,
        ConnectionRegistry<PlayerConnection> registry,
        ServerStats stats,
        IBlockList blockList,
        ChannelTokens<PlayerConnection>? channelTokens,
        int channelPort,
        ILogger<PlayerConnection> logger)
    {
        _options = options;
        _verifier = verifier;
        _store = store;
        _writer = writer;
        _startLimiter = startLimiter;
        _watch = watch;
        _scheduler = scheduler;
        _registry = registry;
        _stats = stats;
        _blockList = blockList;
        _channelTokens = channelTokens;
        _channelPort = channelPort;
        _logger = logger;
        _outbox = new Outbox(options.OutboxCapacity);
        _rate = new MessageRateLimiter(options.MaxMessagesPerSecond, options.MaxShotsPerSecond);
        _pump = new SocketPump(socket, _outbox, this, logger);
    }

    private enum ConnectionState { AwaitingHello, Verifying, Ready, Closing, Closed }

    /// <summary>Which way a message from the game came in.</summary>
    private enum MessagePath { Wss, Channel }

    /// <summary>The path rounds and pings use: the channel once switched, otherwise WSS. Read it under <see cref="_gate"/>.</summary>
    private MessagePath PathInUse => _switched ? MessagePath.Channel : MessagePath.Wss;

    /// <summary>
    /// Runs the connection until it has closed. The registry's drain closes it with serverShutdown: as the drain starts
    /// when no round is running, otherwise once its round has ended and the game has had its result, and at the latest as
    /// the drain ends.
    /// </summary>
    public async Task RunAsync(CancellationToken aborted, ShutdownStatus? shutdown = null)
    {
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        _aborted = abort.Token;
        _scheduler.Register(this);
        Task sending = _pump.SendLoopAsync(_aborted);
        try
        {
            Task receiving;
            WebSocketCloseStatus status;
            var posting = FinishDeliveryAsync();
            // Install both callbacks before the receive loop can admit a round. Keep them until the
            // last post, even if the write already settled and released its place.
            using (_registry.DrainStarted.Register(OnDrainStarted))
            using (_registry.DrainEnded.Register(() => OnDrainEnded(shutdown, posting)))
            {
                receiving = _pump.ReceiveLoopAsync(_aborted);
                status = await posting;
            }

            await _pump.FinishAsync(sending, receiving, status, abort);
            Task? verification;
            lock (_gate)
            {
                verification = _verification;
            }

            await (verification ?? Task.CompletedTask);
        }
        finally
        {
            EndSession();
            _scheduler.Unregister(this);
        }
    }

    private void OnDrainStarted()
    {
        lock (_gate)
        {
            if (!_holdsRoundPlace)
            {
                FailStoppingLocked();
            }
            else
            {
                _draining = true;
            }
        }
    }

    private void OnDrainEnded(ShutdownStatus? shutdown, Task posting)
    {
        shutdown?.TrackDelivery(posting);
        lock (_gate)
        {
            FailStoppingLocked();
        }
    }

    public void OnTick(long nowUs)
    {
        lock (_gate)
        {
            try
            {
                switch (_state)
                {
                    case ConnectionState.AwaitingHello when nowUs - _openedUs > _options.HelloTimeoutMs * 1000L:
                        FailLocked(RankedErrorCodes.ProtocolViolation, $"no hello within {_options.HelloTimeoutMs} ms");
                        break;
                    case ConnectionState.Ready:
                        TickReadyLocked(nowUs);
                        break;
                    case ConnectionState.Closing:
                        TryFinishCloseLocked(nowUs);
                        break;
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "A tick failed for player {SteamId}", _steamId);
                FailLocked(RankedErrorCodes.InternalError, "internal error");
            }

            CloseIfOverflowedLocked();
        }
    }

    private void TickReadyLocked(long nowUs)
    {
        if (_leaderboard.Expired(nowUs))
        {
            FailLocked(RankedErrorCodes.ProtocolViolation, "incomplete leaderboard request");
            return;
        }

        if (nowUs - _lastPongUs > _options.PongTimeoutMs * 1000L)
        {
            LoseLocked($"no pong within {_options.PongTimeoutMs} ms");
            return;
        }

        // The game's count of messages received passes a sequence once it has that message.
        if (_resultSequence is { } result && (_channel?.AcknowledgedByPeer > result || nowUs >= _resultDeadlineUs))
        {
            FailStoppingLocked();
            return;
        }

        if (_channel is not null && !_switched && nowUs - _offerUs > _options.ChannelSwitchWindowMs * 1000L)
        {
            DetachChannelLocked($"no switch within {_options.ChannelSwitchWindowMs} ms of the offer");
        }

        ForgetStalePingsLocked(nowUs);
        if (nowUs >= _nextPingUs)
        {
            long pingId = _nextPingId++;
            _pingsInFlight.Add(pingId, nowUs);
            _nextPingUs += Timing.PingIntervalMs * 1000L;
            if (_nextPingUs <= nowUs)
            {
                _nextPingUs = nowUs + Timing.PingIntervalMs * 1000L;
            }

            PostLocked(new PingMessage { PingId = pingId, RttMs = (int)Math.Min(_rtt.EstimateUs / 1000, RankedPayloadLimits.MaxRttMs) });
        }

        if (_round is { } round)
        {
            AfterRoundCallLocked(round, round.Advance(nowUs));
        }

        // Last, so whatever this tick enqueued goes out with it; between messages this carries resends and acknowledgements.
        // It never waits on a busy session: one thread ticks every player, so a session that's busy now goes next tick.
        _channel?.TryFlush(nowUs);
    }

    /// <summary>
    /// Drops the pings in flight older than <see cref="PingStaleUs"/>. Ids and sent times both only go up, so it walks from
    /// the oldest id and stops at the first one still fresh: a tick that forgets nothing costs one lookup.
    /// </summary>
    private void ForgetStalePingsLocked(long nowUs)
    {
        while (_oldestPingId < _nextPingId)
        {
            if (_pingsInFlight.TryGetValue(_oldestPingId, out long sentUs))
            {
                if (nowUs - sentUs <= PingStaleUs)
                {
                    return;
                }

                _pingsInFlight.Remove(_oldestPingId);
            }

            // Answered already, or just forgotten.
            _oldestPingId++;
        }
    }

    /// <summary>
    /// The channel's first message was a bind with this connection's token. It's taken only while signed in, with no
    /// round running or saving and no channel already. The switch waits for the acknowledgement of <c>bound</c>.
    /// </summary>
    internal bool AttachChannel(BoundChannel channel)
    {
        lock (_gate)
        {
            if (_state != ConnectionState.Ready || _holdsRoundPlace || _channel is not null)
            {
                return false;
            }

            if (!channel.TryEnqueue(RankedCodec.Encode(new BoundMessage()), out uint sequence))
            {
                return false;
            }

            _channel = channel;
            _boundSequence = sequence;
            channel.Flush(ServerClock.NowUs);
            _logger.LogInformation("Player {SteamId} bound a round channel from {Remote}", _steamId, channel.Session.Remote);
            return true;
        }
    }

    /// <summary>
    /// What one datagram on the attached channel carried. Its acknowledgement is handled before its messages, so a
    /// message riding with the acknowledgement of <c>bound</c> already arrives on the switched path.
    /// </summary>
    internal void OnChannelReceipt(BoundChannel channel, ChannelReceipt receipt)
    {
        // Decoded before the lock, as WSS frames are.
        var decoded = new List<(RankedDecodeResult<RankedClientMessage> Result, long ArrivalUs)>(receipt.Delivered.Count);
        foreach (ChannelDelivered delivered in receipt.Delivered)
        {
            decoded.Add((RankedCodec.DecodeClient(delivered.Payload), delivered.ArrivalUs));
        }

        lock (_gate)
        {
            if (_state != ConnectionState.Ready || !ReferenceEquals(_channel, channel))
            {
                return;
            }

            try
            {
                if (!receipt.Ok)
                {
                    RefuseOnChannelLocked($"malformed channel frame: {receipt.Error}");
                }
                else if (_switched || channel.AcknowledgedByPeer <= _boundSequence || TrySwitchLocked())
                {
                    foreach (var (result, arrivalUs) in decoded)
                    {
                        // A message before this one may have closed the connection or let the channel go.
                        if (_state != ConnectionState.Ready || !ReferenceEquals(_channel, channel))
                        {
                            break;
                        }

                        if (!result.Ok)
                        {
                            RefuseOnChannelLocked(MalformedMessage);
                            break;
                        }

                        OnReadyMessageLocked(result.Message!, arrivalUs, MessagePath.Channel);
                    }
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Handling a channel datagram failed for player {SteamId}", _steamId);
                FailLocked(RankedErrorCodes.InternalError, "internal error");
            }

            CloseIfOverflowedLocked();
        }
    }

    /// <summary>
    /// The attached channel's session has closed. A switched channel takes the connection with it; one not switched to
    /// is simply let go, and the connection carries on over WSS.
    /// </summary>
    internal void OnChannelClosed(BoundChannel channel, string reason)
    {
        lock (_gate)
        {
            if (_state == ConnectionState.Closed || !ReferenceEquals(_channel, channel))
            {
                return;
            }

            _channel = null;
            if (!_switched)
            {
                _logger.LogInformation("Player {SteamId} carries on over WSS: the channel closed ({Reason}) before the switch", _steamId, reason);
                return;
            }

            if (_state == ConnectionState.Closing)
            {
                FinishCloseLocked();
                return;
            }

            switch (reason)
            {
                case ChannelCloseReasons.Flooded:
                    // Only records DTLS authenticated count toward an established session's limit, so these were the game's.
                    FailLocked(RankedErrorCodes.ProtocolViolation, "channel flooded");
                    break;
                case ChannelCloseReasons.Stopped:
                    // The listener stops only with the server, whichever of the two hears of it first.
                    FailStoppingLocked();
                    break;
                default:
                    LoseLocked($"channel lost: {reason}");
                    break;
            }
        }
    }

    /// <summary>A round running or saving over WSS keeps its path even when the game acknowledges <c>bound</c>.</summary>
    private bool TrySwitchLocked()
    {
        if (_holdsRoundPlace)
        {
            DetachChannelLocked("a round started over WSS before the switch");
            return false;
        }

        _switched = true;
        _logger.LogInformation("Player {SteamId} switched to the round channel", _steamId);
        return true;
    }

    /// <summary>Closes a channel the connection hasn't switched to; the connection carries on over WSS.</summary>
    private void DetachChannelLocked(string detail)
    {
        if (_channel is not { } channel)
        {
            return;
        }

        _channel = null;
        _logger.LogInformation("Player {SteamId} carries on over WSS: {Detail}", _steamId, detail);
        channel.Session.Close(ChannelDetachedReason);
    }

    /// <summary>
    /// A malformed frame or message on the channel, or a second bind. On a channel already switched to it's a protocol
    /// violation; on one not yet switched to, the channel is let go and the connection carries on over WSS.
    /// </summary>
    private void RefuseOnChannelLocked(string detail)
    {
        if (!_switched)
        {
            DetachChannelLocked(detail);
            return;
        }

        FailLocked(RankedErrorCodes.ProtocolViolation, detail);
    }

    void IFrameSink.OnFrame(ReadOnlySpan<byte> utf8, long arrivalUs) => OnFrame(utf8, arrivalUs);

    void IFrameSink.OnBadFrame(string detail) => Fail(RankedErrorCodes.ProtocolViolation, detail);

    void IFrameSink.OnLost(string detail, WebSocketCloseStatus status) => Lose(detail, status);

    private void OnFrame(ReadOnlySpan<byte> utf8, long arrivalUs)
    {
        var decoded = RankedCodec.DecodeClient(utf8);
        lock (_gate)
        {
            if (_state is ConnectionState.Closing or ConnectionState.Closed)
            {
                return;
            }

            if (!decoded.Ok)
            {
                FailLocked(RankedErrorCodes.ProtocolViolation, MalformedMessage);
                return;
            }

            try
            {
                switch (_state)
                {
                    case ConnectionState.AwaitingHello:
                        OnFirstMessageLocked(decoded.Message!);
                        break;
                    case ConnectionState.Verifying:
                        FailLocked(RankedErrorCodes.ProtocolViolation, "a message arrived during sign-in");
                        break;
                    case ConnectionState.Ready:
                        OnReadyMessageLocked(decoded.Message!, arrivalUs, MessagePath.Wss);
                        break;
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Handling a message failed for player {SteamId}", _steamId);
                FailLocked(RankedErrorCodes.InternalError, "internal error");
            }

            CloseIfOverflowedLocked();
        }
    }

    private void OnFirstMessageLocked(RankedClientMessage message)
    {
        if (message is not HelloMessage hello)
        {
            FailLocked(RankedErrorCodes.ProtocolViolation, "the first message must be hello");
            return;
        }

        _steamId = hello.SteamId;
        if (hello.ProtocolVersion != RankedProtocol.Version)
        {
            FailLocked(RankedErrorCodes.VersionMismatch, $"protocol version {hello.ProtocolVersion} is not {RankedProtocol.Version}");
            return;
        }

        _state = ConnectionState.Verifying;
        _claims = new ClientClaims(hello.BuildId, hello.ProtectionStatus, hello.ProtocolVersion);
        byte[] ticket = Convert.FromHexString(hello.Ticket);
        ulong steamId = hello.SteamId;

        // On the thread pool, so the verifier never runs under the lock.
        _verification = Task.Run(() => VerifyAsync(steamId, ticket));
    }

    /// <summary>
    /// A message from a signed-in game, by the path it came in on. Round messages travel on the path in use, WSS until
    /// the switch and the channel from then on; on the other path they're a protocol violation, as is hello on the
    /// channel, switched or not, and bind on WSS. A pong is matched on either path, so pings in flight at the switch are
    /// still answered.
    /// </summary>
    private void OnReadyMessageLocked(RankedClientMessage message, long arrivalUs, MessagePath via)
    {
        if (!_rate.TryCount(arrivalUs, isShot: message is ShotMessage))
        {
            int n = _rate.LastRefusalWasShots ? _options.MaxShotsPerSecond : _options.MaxMessagesPerSecond;
            FailLocked(RankedErrorCodes.RateLimited, $"more than {n} {(_rate.LastRefusalWasShots ? "shots" : "messages")} a second");
            return;
        }

        switch (message)
        {
            case PongMessage pong:
                OnPongLocked(pong, arrivalUs);
                break;
            case HelloMessage when via == MessagePath.Channel:
                FailLocked(RankedErrorCodes.ProtocolViolation, "hello is only valid on WSS");
                break;
            case HelloMessage:
                FailLocked(RankedErrorCodes.ProtocolViolation, "already signed in");
                break;
            case BindMessage when via == MessagePath.Wss:
                FailLocked(RankedErrorCodes.ProtocolViolation, "bind is only valid on the channel");
                break;
            case BindMessage:
                RefuseOnChannelLocked("the channel is already bound");
                break;
            case LeaderboardMessage when via != MessagePath.Wss || _round is not null:
                FailLocked(RankedErrorCodes.ProtocolViolation, "leaderboard requests require an idle WSS connection");
                break;
            case LeaderboardMessage part:
                OnLeaderboardLocked(part, arrivalUs);
                break;
            case StartRoundMessage or ShotMessage or StopRoundMessage when via != PathInUse:
                FailLocked(RankedErrorCodes.ProtocolViolation, _switched ? "round messages travel on the channel" : "round messages travel over WSS");
                break;
            case StartRoundMessage:
                OnStartRoundLocked(arrivalUs);
                break;
            case ShotMessage shot:
                OnShotLocked(shot, arrivalUs);
                break;
            case StopRoundMessage stop:
                OnStopRoundLocked(stop, arrivalUs);
                break;
        }
    }

    private void OnStartRoundLocked(long arrivalUs)
    {
        if (_round is not null)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "a round is already running" });
            return;
        }

        if (_leaderboard.Assembling || _readingLeaderboard)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "a leaderboard request is in progress" });
            return;
        }

        if (_holdsRoundPlace || !_writer.Healthy)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "the server is busy saving rounds" });
            return;
        }

        if (_watch?.IsBlocked(this) == true)
        {
            FailLocked(RankedErrorCodes.Blocked, "this player is blocked");
            return;
        }

        if (_watch?.IsDiskLow == true)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "the server can't store rounds right now" });
            return;
        }

        if (!_registry.TryStartRound())
        {
            if (_registry.IsDraining)
            {
                // The drain has started, but hasn't reached this connection yet.
                FailStoppingLocked();
                return;
            }

            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "the server is full" });
            return;
        }

        _holdsRoundPlace = true;
        try
        {
            // A full or draining server must not consume the player's next start.
            if (!_startLimiter.TryStart(_steamId!.Value, arrivalUs))
            {
                ReleaseRoundPlaceLocked();
                PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "too many round starts: wait a few seconds" });
                return;
            }

            StartRoundLocked(arrivalUs);
        }
        catch
        {
            // With a round, its end releases the place.
            if (_round is null)
            {
                ReleaseRoundPlaceLocked();
            }

            throw;
        }
    }

    private void StartRoundLocked(long arrivalUs)
    {
        long roundId = NewRoundId();
        string transport = PathInUse == MessagePath.Channel ? RankedTransports.Channel : RankedTransports.Wss;
        var setup = new RankedRoundSetup(
            roundId, RankedTargetSource.NewRoundKey(), _steamId!.Value, RankedBoard.CurrentId, Timing, _claims!, [.. _rtt.Recent], transport);
        _round = new RankedRound(setup, arrivalUs);
        _stats.RoundStarted();
        _shotsInRound = 0;
        PostLocked(RoundMessages.Starting(roundId));
    }

    private void OnShotLocked(ShotMessage shot, long arrivalUs)
    {
        if (_round is not { } round)
        {
            // The record is closed. A late shot must not reset the counts while its result awaits commit.
            var result = _pending is { } pending && pending.Id == shot.RoundId ? pending.Ended.Result : null;
            PostLocked(RoundMessages.ToMessage(
                shot.RoundId, new ShotDecidedEvent(shot.Sequence, ShotStatus.Rejected, RankedRejectReasons.NotRunning,
                    shot.TargetId, result?.Hits ?? 0, result?.Misses ?? 0)));
            return;
        }

        if (++_shotsInRound > _options.MaxShotsPerRound)
        {
            FailLocked(RankedErrorCodes.RateLimited, $"more than {_options.MaxShotsPerRound} shots in one round");
            return;
        }

        var claim = new RankedShotClaim(shot.RoundId, shot.Sequence, shot.TargetId, shot.TargetTick, shot.X, shot.Y);
        AfterRoundCallLocked(round, round.Shot(arrivalUs, claim, handledUs: ServerClock.NowUs));
    }

    /// <summary>A stop for any round but the active one is ignored: an honest client can race the round's end.</summary>
    private void OnStopRoundLocked(StopRoundMessage stop, long arrivalUs)
    {
        if (_round is { } round && round.RoundId == stop.RoundId)
        {
            AfterRoundCallLocked(round, round.Abort(StopReason(stop.Reason), arrivalUs));
        }
    }

    private void OnPongLocked(PongMessage pong, long arrivalUs)
    {
        // An arrival before the send can only come from a client guessing the next id.
        if (!_pingsInFlight.Remove(pong.PingId, out long sentUs) || arrivalUs < sentUs)
        {
            FailLocked(RankedErrorCodes.ProtocolViolation, $"pong {pong.PingId} answers no ping in flight");
            return;
        }

        var sample = new PingSample(sentUs, arrivalUs);
        _rtt.Add(sample);
        _round?.NotePing(sample);
        _stats.Rtt(sample.RttUs);
        _lastPongUs = arrivalUs;
    }

    /// <summary>Only the terminal event waits for a commit. All decisions from this call go out in order.</summary>
    private void AfterRoundCallLocked(RankedRound round, IReadOnlyList<RankedEvent> events)
    {
        foreach (RankedEvent e in events)
        {
            if (e is RoundEndedEvent ended)
            {
                var finishedUtc = DateTimeOffset.UtcNow;
                var record = round.Record;
                ClearRoundLocked(completed: round.Phase == RankedPhase.Completed, keepPlace: true);
                var write = _writer.Submit(record, finishedUtc);
                _pending = new PendingSave(round.RoundId, ended, PathInUse, write);
                _ = SettleAsync(round.RoundId, write);
                continue;
            }

            if (e is ShotDecidedEvent { Status: ShotStatus.Rejected, Reason: RankedRejectReasons.Late })
            {
                _stats.LateRejection();
            }

            PostLocked(RoundMessages.ToMessage(round.RoundId, e));
        }
    }

    /// <summary>
    /// Clears the active round and releases its place in the registry, unless <paramref name="keepPlace"/> leaves that to
    /// settlement. A no-op with no round.
    /// </summary>
    private void ClearRoundLocked(bool completed, bool keepPlace = false)
    {
        if (_round is not null)
        {
            _round = null;
            _stats.RoundEnded(completed);
            if (!keepPlace)
            {
                ReleaseRoundPlaceLocked();
            }
        }
    }

    /// <summary>Gives back the place <see cref="ConnectionRegistry{TConnection}.TryStartRound"/> reserved, if it's still held.</summary>
    private void ReleaseRoundPlaceLocked()
    {
        if (_holdsRoundPlace)
        {
            _holdsRoundPlace = false;
            _registry.EndRound();
        }
    }

    /// <summary>Aborts the active round as the connection closes. It never throws, so the close always finishes.</summary>
    private void AbortRoundLocked(RankedAbortReason reason)
    {
        if (_round is not { } round)
        {
            return;
        }

        try
        {
            AfterRoundCallLocked(round, round.Abort(reason, ServerClock.NowUs));
        }
        catch (Exception e)
        {
            ClearRoundLocked(completed: false);
            _logger.LogError(e, "Aborting round {RoundId} of player {SteamId} failed", round.RoundId, _steamId);
        }
    }

    private static RankedAbortReason StopReason(string reason) => reason switch
    {
        RankedStopReasons.Restart => RankedAbortReason.Restart,
        RankedStopReasons.Menu => RankedAbortReason.Menu,
        RankedStopReasons.FocusLoss => RankedAbortReason.FocusLoss,
        RankedStopReasons.DisplayChange => RankedAbortReason.DisplayChange,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "The codec admits only the known stop reasons."),
    };

    /// <summary>Why closing aborts the round: the error that closed it, and otherwise a lost connection.</summary>
    private static RankedAbortReason CloseReason(string? errorCode) => errorCode switch
    {
        RankedErrorCodes.ProtocolViolation => RankedAbortReason.ProtocolViolation,
        RankedErrorCodes.ServerShutdown => RankedAbortReason.ServerShutdown,
        RankedErrorCodes.AuthFailed => RankedAbortReason.SteamInvalid,
        RankedErrorCodes.Replaced => RankedAbortReason.Replaced,
        RankedErrorCodes.RateLimited => RankedAbortReason.ProtocolViolation,
        _ => RankedAbortReason.ConnectionLost,
    };

    /// <summary>A random round id in [0, 2^63).</summary>
    private static long NewRoundId()
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadInt64LittleEndian(bytes) & long.MaxValue;
    }

    private async Task VerifyAsync(ulong steamId, byte[] ticket)
    {
        string? failure;
        bool gaveUp = false;
        IdentityResult identity = IdentityResult.Unavailable;
        Task<IdentityResult>? verifying = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_aborted);
            timeout.CancelAfter(_options.VerifyTimeoutMs);
            verifying = _verifier.VerifyAsync(steamId, ticket, reason => Withdraw(steamId, reason), timeout.Token);
            identity = await verifying.WaitAsync(timeout.Token);
            failure = identity.Verdict switch
            {
                IdentityVerdict.Accepted when identity.Session is not null => null,
                IdentityVerdict.Accepted => "the login service accepted without a session",
                IdentityVerdict.Rejected => "the ticket was rejected",
                _ => "the login service is unavailable",
            };
        }
        catch (OperationCanceledException)
        {
            failure = "the login service did not answer in time";

            // The connection's own end cancelled it, not the verification's timeout: nothing failed to sign in.
            gaveUp = _aborted.IsCancellationRequested;
            EndLateSession(verifying, steamId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Verifying player {SteamId} failed", steamId);
            failure = "the login service failed";
        }

        // On the verification worker. Neither the block list nor the database runs under the connection lock.
        Admission? admission = failure is null ? CheckIn(steamId, identity.Lease) : null;
        bool accepted = false;
        PlayerConnection? displaced = null;
        lock (_gate)
        {
            if (_state == ConnectionState.Verifying)
            {
                if (admission is { Blocked: false } && _withdrawnWhileVerifying is null && !_aborted.IsCancellationRequested
                    && _registry.TrySignIn(steamId, this, identity.Lease, out displaced))
                {
                    AcceptLocked(steamId, identity.Session!, admission.Best);
                    accepted = true;
                }
                else if (_registry.IsDraining)
                {
                    // The registry can refuse the precommit check or the final sign-in before our drain callback runs.
                    FailStoppingLocked();
                }
                else if (failure is not null)
                {
                    if (!gaveUp)
                    {
                        _stats.SignInFailed();
                    }

                    FailLocked(RankedErrorCodes.AuthFailed, failure);
                }
                else if (_withdrawnWhileVerifying is { } withdrawnReason)
                {
                    _stats.SignInFailed();
                    FailLocked(RankedErrorCodes.AuthFailed, $"Steam withdrew the sign-in: {withdrawnReason}");
                }
                else if (admission is null && identity.Lease.IsCurrent && !_aborted.IsCancellationRequested)
                {
                    FailLocked(RankedErrorCodes.InternalError, "internal error");
                }
                else if (admission is { Blocked: true })
                {
                    FailLocked(RankedErrorCodes.Blocked, "this player is blocked");
                }
                else
                {
                    _stats.SignInFailed();
                    FailLocked(RankedErrorCodes.AuthFailed, "the sign-in is no longer current");
                }

                CloseIfOverflowedLocked();
            }
        }

        if (!accepted)
        {
            // A result that arrived after the connection left Verifying, or a refusal or failure that came with a session.
            DisposeSession(identity.Session, steamId);
        }

        if (displaced is not null)
        {
            // Only now, with this connection's lock released: the displaced one takes its own.
            _logger.LogInformation("Player {SteamId} signed in again: the earlier connection is replaced", steamId);
            displaced.Fail(RankedErrorCodes.Replaced, "signed in elsewhere");
        }
    }

    private Admission? CheckIn(ulong steamId, SignInLease lease)
    {
        // The store calls this once more just before commit. No SQL runs with the connection lock held.
        bool CanAdmit()
        {
            lock (_gate)
            {
                return _state == ConnectionState.Verifying && _withdrawnWhileVerifying is null
                    && !_aborted.IsCancellationRequested && lease.IsCurrent && !_registry.IsDraining;
            }
        }

        if (!CanAdmit())
        {
            return null;
        }

        try
        {
            return _blockList.IsBlocked(steamId) ? new Admission(true, null) : _store.CheckIn(steamId, DateTimeOffset.UtcNow, CanAdmit);
        }
        catch (Exception)
        {
            _logger.LogError("Checking ranked admission for player {SteamId} failed", steamId);
            return null;
        }
    }

    /// <summary>A verification the connection stopped waiting for may still succeed; its session must not outlive us.</summary>
    private void EndLateSession(Task<IdentityResult>? verifying, ulong steamId)
    {
        verifying?.ContinueWith(
            t => DisposeSession(t.Result.Session, steamId),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void DisposeSession(IDisposable? session, ulong? steamId)
    {
        try
        {
            session?.Dispose();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Ending the login session of player {SteamId} failed", steamId);
        }
    }

    /// <summary>
    /// Steam withdrew the ticket: while signed in, the connection closes and its round aborts as steamInvalid. While
    /// verifying, the withdrawal is kept and fails the sign-in when its accept is applied.
    /// </summary>
    private void Withdraw(ulong steamId, string reason)
    {
        lock (_gate)
        {
            if (_state == ConnectionState.Verifying)
            {
                _withdrawnWhileVerifying ??= reason;
                return;
            }

            if (_state != ConnectionState.Ready)
            {
                return;
            }

            _logger.LogWarning("Steam withdrew the sign-in of player {SteamId}: {Reason}", steamId, reason);
            FailLocked(RankedErrorCodes.AuthFailed, $"Steam withdrew the sign-in: {reason}");
            CloseIfOverflowedLocked();
        }
    }

    private void AcceptLocked(ulong steamId, IDisposable session, BestEntryDto? best)
    {
        _state = ConnectionState.Ready;
        _identitySession = session;
        long nowUs = ServerClock.NowUs;
        PostLocked(new WelcomeMessage
        {
            SteamId = steamId,
            ServerVersion = ServerVersion,
            BoardId = RankedBoard.CurrentId,
            Timing = new TimingRulesDto
            {
                Version = Timing.Version,
                RenderMarginTicks = Timing.RenderMarginTicks,
                JitterTicks = Timing.JitterTicks,
                CapTicks = Timing.CapTicks,
                MaxAgeTicks = Timing.MaxAgeTicks,
                PingIntervalMs = Timing.PingIntervalMs,
                PingWindow = Timing.PingWindow,
            },
            Best = best,
        });
        if (_channelTokens is not null)
        {
            // Always over WSS. The switch window counts from here.
            PostLocked(new ChannelOfferMessage { Port = _channelPort, Token = _channelTokens.Issue(this, nowUs) });
            _offerUs = nowUs;
        }

        _lastPongUs = nowUs;
        _nextPingUs = nowUs + Timing.PingIntervalMs * 1000L;
        _logger.LogInformation("Player {SteamId} signed in", steamId);
    }

    /// <summary>
    /// Posts the message on its path. Once switched, the messages <see cref="TravelsOnChannel"/> names go on the channel
    /// and never over WSS: if the channel is already gone, the connection is closing and they're dropped. Everything
    /// else, and everything before the switch, goes over WSS. Returns the message's sequence on the channel, or null when
    /// it isn't on its way there.
    /// </summary>
    /// <remarks>
    /// Posting never closes the connection. When a post overflows the outbox or the channel,
    /// <see cref="CloseIfOverflowedLocked"/> closes it once the handler has finished, so a close never falls between a
    /// round call and the posting of its events.
    /// </remarks>
    private uint? PostLocked(RankedServerMessage message)
    {
        if (_switched && TravelsOnChannel(message))
        {
            // A refused enqueue marks the channel overflowed.
            return _channel is { } channel && channel.TryEnqueue(EncodeForChannel(message), out uint sequence) ? sequence : null;
        }

        _outbox.TryPost(RankedCodec.Encode(message));
        return null;
    }

    /// <summary>
    /// A switched connection sends round messages, pings and non-closing errors on the channel.
    /// Closing errors go straight to the WSS outbox. <see cref="AttachChannel"/> enqueues bound before the switch.
    /// </summary>
    private static bool TravelsOnChannel(RankedServerMessage message) =>
        message is RoundStartingMessage or TargetSpawnedMessage or TargetChangedMessage or ShotDecidedMessage
            or RoundEndedMessage or PingMessage or ServerErrorMessage;

    /// <summary>An error's message is cut to the channel's limit, so it always fits one channel message.</summary>
    private static byte[] EncodeForChannel(RankedServerMessage message) => RankedCodec.Encode(
        message is ServerErrorMessage { Message.Length: > ChannelLimits.MaxChannelErrorMessageLength } error
            ? error with { Message = error.Message[..ChannelLimits.MaxChannelErrorMessageLength] }
            : message);

    /// <summary>Ends every handler that posts: a client that stopped reading or acknowledging is lost, and its round is aborted.</summary>
    private void CloseIfOverflowedLocked()
    {
        if (_outbox.Overflowed)
        {
            LoseLocked("the outbox overflowed");
        }
        else if (_channel is { Overflowed: true })
        {
            LoseLocked("the channel overflowed");
        }
    }

    private void Fail(string code, string detail)
    {
        lock (_gate)
        {
            FailLocked(code, detail);
        }
    }

    /// <summary>Sends the error, then closes with 1008, or 1001 for serverShutdown.</summary>
    private void FailLocked(string code, string detail)
    {
        var status = code == RankedErrorCodes.ServerShutdown ? WebSocketCloseStatus.EndpointUnavailable : WebSocketCloseStatus.PolicyViolation;
        BeginCloseLocked(code, detail, status);
    }

    private void FailStoppingLocked() => FailLocked(RankedErrorCodes.ServerShutdown, "the server is stopping");

    /// <summary>Closes without an error message: the client is gone, silent or not reading.</summary>
    private void LoseLocked(string detail) => BeginCloseLocked(null, detail, WebSocketCloseStatus.PolicyViolation);

    private void Lose(string detail, WebSocketCloseStatus status)
    {
        lock (_gate)
        {
            BeginCloseLocked(null, detail, status);
        }
    }

    private void EndSession()
    {
        ulong? steamId;
        IDisposable? session;
        string reason;
        lock (_gate)
        {
            steamId = _steamId;
            session = _identitySession;
            _identitySession = null;
            reason = _closeReason;
        }

        _logger.LogInformation("Player {SteamId} disconnected: {Reason}", steamId, reason);
        DisposeSession(session, steamId);
    }
}
