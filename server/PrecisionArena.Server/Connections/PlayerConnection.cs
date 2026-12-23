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
/// <see cref="_gate"/> may be held while the <see cref="RoundWriter"/> takes a round, whose thread calls back holding no
/// lock. No store call is ever made under it.
/// </remarks>
internal sealed class PlayerConnection : ITickable, IFrameSink, IWatchedPlayer
{
    private const string ChannelDetachedReason = "detached";
    private const string ConnectionClosedReason = "the connection closed";

    /// <summary>A ping unanswered this long is forgotten, so a client that skips pongs can't grow the map without bound.</summary>
    private const long PingStaleUs = 10_000_000;

    /// <summary>How long after a round's end a draining connection waits for the game to acknowledge the result on the channel.</summary>
    private const long ResultGraceUs = 2_000_000;

    private const int MaxBoardRequestsPerSecond = 15;

    private static readonly TimingRules Timing = TimingRules.V1;
    private static readonly string ServerVersion =
        typeof(PlayerConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly SocketPump _pump;
    private readonly RankedServerOptions _options;
    private readonly IIdentityVerifier _verifier;
    private readonly IRoundStore _store;
    private readonly RoundScheduler _scheduler;
    private readonly ConnectionRegistry<PlayerConnection> _registry;
    private readonly ServerStats _stats;
    private readonly RoundWriter _writer;
    private readonly RoundStartLimiter _startLimiter;
    private readonly StoreWatch _watch;
    private volatile PlayerAccess _access;
    private readonly ChannelTokens<PlayerConnection>? _channelTokens;
    private readonly int _channelPort;
    private readonly ILogger<PlayerConnection> _logger;
    private readonly Outbox _outbox;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _openedUs = ServerClock.NowUs;
    private CancellationToken _aborted;

    // Guarded by _gate.
    private ConnectionState _state = ConnectionState.AwaitingHello;
    private ulong? _steamId;
    private long? _playerId;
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

    // A completed round's result while the writer stores it; its round place is held meanwhile.
    private RoundEndedMessage? _unsaved;

    // Set once a round has ended on the channel during the drain: its roundEnded's sequence there, and when to stop waiting
    // for the game to acknowledge it.
    private uint? _resultSequence;
    private long _resultDeadlineUs;
    private readonly MessageRateLimiter _rate;
    private WebSocketCloseStatus _closeStatus;
    private string _closeReason = "";

    // Guarded by _gate. One board read at a time, and RunAsync waits for the last.
    private readonly MessageRateLimiter _boardRate = new(MaxBoardRequestsPerSecond, MaxBoardRequestsPerSecond);
    private Task? _boardRead;
    private bool _readingBoard;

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
        RoundScheduler scheduler,
        ConnectionRegistry<PlayerConnection> registry,
        ServerStats stats,
        RoundWriter writer,
        RoundStartLimiter startLimiter,
        StoreWatch watch,
        ChannelTokens<PlayerConnection>? channelTokens,
        int channelPort,
        ILogger<PlayerConnection> logger)
    {
        _options = options;
        _verifier = verifier;
        _store = store;
        _scheduler = scheduler;
        _registry = registry;
        _stats = stats;
        _writer = writer;
        _startLimiter = startLimiter;
        _watch = watch;
        _channelTokens = channelTokens;
        _channelPort = channelPort;
        _logger = logger;
        _outbox = new Outbox(options.OutboxCapacity);
        _rate = new MessageRateLimiter(options.MaxMessagesPerSecond, options.MaxShotsPerSecond);
        _pump = new SocketPump(socket, _outbox, this, logger);
    }

    private enum ConnectionState { AwaitingHello, Verifying, Ready, Closed }

    /// <summary>Which way a message from the game came in.</summary>
    private enum MessagePath { Wss, Channel }

    /// <summary>The store's id for the signed-in player, or null before that. Read by the <see cref="StoreWatch"/>'s thread.</summary>
    public long? PlayerId
    {
        get
        {
            lock (_gate)
            {
                return _playerId;
            }
        }
    }

    public void SetAccess(PlayerAccess access) => _access = access;

    /// <summary>The path rounds and pings use: the channel once switched, otherwise WSS. Read it under <see cref="_gate"/>.</summary>
    private MessagePath PathInUse => _switched ? MessagePath.Channel : MessagePath.Wss;

    /// <summary>A round runs, or one has completed and its result waits to be stored: everything that waits for a round waits for both.</summary>
    private bool RoundOrResultPendingLocked => _round is not null || _unsaved is not null;

    /// <summary>
    /// Runs the connection until it has closed. The registry's drain closes it with serverShutdown: as the drain starts
    /// when no round is running, otherwise once its round has ended and the game has had its result, and at the latest as
    /// the drain ends. A completed round's result waits for its save, which outlives the connection if it has to.
    /// </summary>
    public async Task RunAsync(CancellationToken aborted)
    {
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        _aborted = abort.Token;
        _scheduler.Register(this);
        Task sending = _pump.SendLoopAsync(_aborted);
        Task receiving = _pump.ReceiveLoopAsync(_aborted);
        try
        {
            // Either callback runs at once when its token was cancelled before this connection got here.
            using (_registry.DrainStarted.Register(OnDrainStarted))
            using (_registry.DrainEnded.Register(OnDrainEnded))
            {
                await _closing.Task;
            }

            WebSocketCloseStatus status;
            lock (_gate)
            {
                status = _closeStatus;
            }

            await _pump.FinishAsync(sending, receiving, status, abort);
            Task? verification;
            lock (_gate)
            {
                verification = _verification;
            }

            await (verification ?? Task.CompletedTask);
            Task? boardRead;
            lock (_gate)
            {
                boardRead = _boardRead;
            }

            await (boardRead ?? Task.CompletedTask);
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
            // A result still waiting for the game's acknowledgement was stored just before the drain got here.
            if (!RoundOrResultPendingLocked && _resultSequence is null)
            {
                FailStoppingLocked();
            }
            else
            {
                _draining = true;
            }
        }
    }

    private void OnDrainEnded()
    {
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
    /// round running and no channel already; <c>bound</c> then goes out on it, and the switch waits for its acknowledgement.
    /// </summary>
    internal bool AttachChannel(BoundChannel channel)
    {
        lock (_gate)
        {
            if (_state != ConnectionState.Ready || RoundOrResultPendingLocked || _channel is not null)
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
                            RefuseOnChannelLocked($"malformed message: {result.Error}");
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

    /// <summary>The game has acknowledged <c>bound</c>. A round already running over WSS keeps it there, and the channel is let go.</summary>
    private bool TrySwitchLocked()
    {
        if (RoundOrResultPendingLocked)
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
            if (_state == ConnectionState.Closed)
            {
                return;
            }

            if (!decoded.Ok)
            {
                FailLocked(RankedErrorCodes.ProtocolViolation, $"malformed message: {decoded.Error}");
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
            case LeaderboardMessage when via == MessagePath.Channel:
                FailLocked(RankedErrorCodes.ProtocolViolation, "leaderboard is only valid on WSS");
                break;
            case LeaderboardMessage request:
                OnLeaderboardLocked(request, arrivalUs);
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
        if (RoundOrResultPendingLocked || _resultSequence is not null)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "a round is already running" });
            return;
        }

        switch (_access)
        {
            case PlayerAccess.Blocked:
                FailLocked(RankedErrorCodes.Blocked, "this player is blocked");
                return;
            case PlayerAccess.Forgotten:
                FailLocked(RankedErrorCodes.AuthFailed, "sign in again");
                return;
        }

        if (_watch.IsDiskLow)
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "the server can't store rounds right now" });
            return;
        }

        if (!_startLimiter.TryStart(_steamId!.Value, arrivalUs))
        {
            PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "too many round starts: wait a few seconds" });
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
            // No round, so nothing records it: the decision names the shot's own round, and carries the counts of a round
            // that has completed and whose result the game hasn't had yet.
            PostLocked(RoundMessages.ToMessage(shot.RoundId, new ShotDecidedEvent(
                shot.Sequence, ShotStatus.Rejected, RankedRejectReasons.NotRunning, shot.TargetId, _unsaved?.Hits ?? 0, _unsaved?.Misses ?? 0)));
            return;
        }

        if (++_shotsInRound > _options.MaxShotsPerRound)
        {
            FailLocked(RankedErrorCodes.RateLimited, $"more than {_options.MaxShotsPerRound} shots in one round");
            return;
        }

        var claim = new RankedShotClaim(shot.RoundId, shot.Sequence, shot.TargetId, shot.TargetTick, shot.X, shot.Y);
        AfterRoundCallLocked(round, round.Shot(arrivalUs, claim));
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

    /// <summary>Refusals go in the page, never as an error: the game's round session ends its round on any error.</summary>
    private void OnLeaderboardLocked(LeaderboardMessage request, long arrivalUs)
    {
        if (!_boardRate.TryCount(arrivalUs, isShot: false))
        {
            PostLocked(Refusal(request, RankedBoardRefusals.RateLimited));
            return;
        }

        // The place is asked for last: one taken is given back only by the read.
        if (RoundOrResultPendingLocked || _resultSequence is not null || _readingBoard || !_registry.BoardReads.Wait(0))
        {
            PostLocked(Refusal(request, RankedBoardRefusals.Busy));
            return;
        }

        _readingBoard = true;
        long playerId = _playerId!.Value;
        _boardRead = Task.Run(() => ReadBoard(request, playerId)); // never under the lock: it waits for the disk
    }

    private void ReadBoard(LeaderboardMessage request, long playerId)
    {
        LeaderboardPageMessage answer;
        try
        {
            BoardPage page = request.Kind == RankedLeaderboardKinds.Top
                ? _store.Top(RankedBoard.CurrentId, playerId, request.Offset, RankedProtocol.LeaderboardPageSize)
                : _store.Friends(RankedBoard.CurrentId, playerId, request.FriendIds);
            answer = new LeaderboardPageMessage { RequestId = request.RequestId, Entries = page.Entries, YourEntry = page.YourEntry, Refused = null };
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Reading the board for player {SteamId} failed", _steamId);
            answer = Refusal(request, RankedBoardRefusals.Unavailable);
        }
        finally
        {
            // Before the answer goes out, so that the next request finds the place free.
            _registry.BoardReads.Release();
        }

        lock (_gate)
        {
            _readingBoard = false;
            if (_state == ConnectionState.Ready)
            {
                PostLocked(answer);
                CloseIfOverflowedLocked();
            }
        }
    }

    private static LeaderboardPageMessage Refusal(LeaderboardMessage request, string reason) =>
        new() { RequestId = request.RequestId, Entries = [], YourEntry = null, Refused = reason };

    /// <summary>
    /// Takes what one <see cref="RankedRound"/> call returned, once it has returned: a round that has just ended is
    /// cleared and queued for the <see cref="RoundWriter"/>, exactly once, and then the call's events go out in order, all
    /// but a completed round's <c>roundEnded</c>, which <see cref="OnSaved"/> posts once it is stored. While the server
    /// drains, the connection closes behind an aborted round's events: at once over WSS, where the closing error follows
    /// them in order, but on the channel only once the game has acknowledged roundEnded (see
    /// <see cref="TickReadyLocked"/>), because that error goes over WSS and could overtake it. Until then the round keeps
    /// its place, so the drain waits too.
    /// </summary>
    private void AfterRoundCallLocked(RankedRound round, IReadOnlyList<RankedEvent> events)
    {
        bool completed = round.Phase is RankedPhase.Completed;
        bool aborted = round.Phase is RankedPhase.Aborted;

        // Asked of the registry too, as in OnSavedLocked: the drain may have started and not reached this connection yet.
        if (aborted)
        {
            _draining |= _registry.IsDraining;
        }

        // Not when it was a close that aborted the round: the connection has left Ready then, and waits for nothing.
        bool awaitsResult = aborted && _draining && _switched && _state == ConnectionState.Ready;
        bool refused = false;
        if (completed || aborted)
        {
            // A completed round keeps its place until it's saved, so at most MaxRounds of them ever wait for the writer.
            ClearRoundLocked(completed, keepPlace: completed || awaitsResult);

            // Queued before anything is posted, so whatever the game hears of is on its way to the store. The writer
            // calls back under _gate, so not before this method is done.
            refused = !_writer.TryEnqueue(_playerId!.Value, round.Record, completed ? OnSaved : null);
            if (completed && !refused)
            {
                // Only once it's queued: a result that nothing would ever save would hold the round's place for good.
                foreach (RankedEvent e in events)
                {
                    if (e is RoundEndedEvent)
                    {
                        _unsaved = (RoundEndedMessage)RoundMessages.ToMessage(round.RoundId, e);
                    }
                }
            }
        }

        uint? resultSequence = null;
        foreach (RankedEvent e in events)
        {
            if (e is ShotDecidedEvent { Status: ShotStatus.Rejected, Reason: RankedRejectReasons.Late })
            {
                _stats.LateRejection();
            }

            // An official result is shown only once it's stored.
            if (completed && e is RoundEndedEvent)
            {
                continue;
            }

            uint? sequence = PostLocked(RoundMessages.ToMessage(round.RoundId, e));
            if (e is RoundEndedEvent)
            {
                resultSequence = sequence;
            }
        }

        if (refused)
        {
            _logger.LogError("Round {RoundId} of player {SteamId} was not saved: the writer refused it", round.RoundId, _steamId);
            if (completed)
            {
                // Does nothing to a connection already closing; either way the close releases the round's place.
                FailLocked(RankedErrorCodes.InternalError, "the round could not be saved");
                return;
            }
        }

        if (awaitsResult && resultSequence is not null)
        {
            _resultSequence = resultSequence;
            _resultDeadlineUs = ServerClock.NowUs + ResultGraceUs;
        }
        else if (aborted && _draining)
        {
            // Nothing happens when it was a close that aborted the round: the connection is closed already.
            FailStoppingLocked();
        }
    }

    /// <summary>On the writer's thread, with no lock held. It never throws: the round's place must not be left behind.</summary>
    private void OnSaved(SavedRound? saved)
    {
        lock (_gate)
        {
            try
            {
                OnSavedLocked(saved);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Reporting a saved round failed for player {SteamId}", _steamId);
                FailLocked(RankedErrorCodes.InternalError, "internal error");
            }

            CloseIfOverflowedLocked();
        }
    }

    /// <summary>
    /// The completed round is stored, or, with null, could not be. The round's place ends here, unless the server drains
    /// and the result went out on the channel: then it's kept until the game acknowledges it (see
    /// <see cref="TickReadyLocked"/>).
    /// </summary>
    private void OnSavedLocked(SavedRound? saved)
    {
        RoundEndedMessage result = _unsaved!;
        _unsaved = null;
        if (_state != ConnectionState.Ready)
        {
            ReleaseRoundPlaceLocked();
            return;
        }

        if (saved is null)
        {
            // The close releases the place.
            FailLocked(RankedErrorCodes.InternalError, "the round could not be saved");
            return;
        }

        // Asked of the registry too: it starts draining a moment before it tells each connection, and a place released in
        // between would let the drain close the channel ahead of this result.
        _draining |= _registry.IsDraining;
        uint? sequence = PostLocked(result with { NewBest = saved.NewBest, Rank = saved.Rank });
        if (_draining && _switched && sequence is not null)
        {
            _resultSequence = sequence;
            _resultDeadlineUs = ServerClock.NowUs + ResultGraceUs;
            return;
        }

        ReleaseRoundPlaceLocked();
        if (_draining)
        {
            FailStoppingLocked();
        }
    }

    /// <summary>
    /// Clears the active round and releases its place in the registry, unless <paramref name="keepPlace"/> leaves that to
    /// the connection's close: a no-op with no round.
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
        IDisposable? session = null;
        Task<IdentityResult>? verifying = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_aborted);
            timeout.CancelAfter(_options.VerifyTimeoutMs);
            verifying = _verifier.VerifyAsync(steamId, ticket, reason => Withdraw(steamId, reason), timeout.Token);
            IdentityResult result = await verifying.WaitAsync(timeout.Token);
            session = result.Session;
            failure = result.Verdict switch
            {
                IdentityVerdict.Accepted when session is not null => null,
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

        // Asked outside the lock: the store may take a moment. Null without a failure when the store failed.
        PlayerSignIn? signIn = failure is null ? SignInToStore(steamId) : null;
        bool accepted = false;
        PlayerConnection? displaced = null;
        lock (_gate)
        {
            if (_state == ConnectionState.Verifying)
            {
                if (failure is not null)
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
                else if (signIn is null)
                {
                    FailLocked(RankedErrorCodes.InternalError, "internal error");
                }
                else if (signIn.Blocked)
                {
                    FailLocked(RankedErrorCodes.Blocked, "this player is blocked");
                }
                else
                {
                    AcceptLocked(steamId, session!, signIn);
                    displaced = _registry.SignIn(steamId, this);
                    accepted = true;
                }

                CloseIfOverflowedLocked();
            }
        }

        if (!accepted)
        {
            // A result that arrived after the connection left Verifying, or a refusal or failure that came with a session.
            DisposeSession(session, steamId);
        }

        if (displaced is not null)
        {
            // Only now, with this connection's lock released: the displaced one takes its own.
            _logger.LogInformation("Player {SteamId} signed in again: the earlier connection is replaced", steamId);
            displaced.Fail(RankedErrorCodes.Replaced, "signed in elsewhere");
        }
    }

    private PlayerSignIn? SignInToStore(ulong steamId)
    {
        try
        {
            return _store.SignIn(steamId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Looking up player {SteamId} in the store failed", steamId);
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

    private void AcceptLocked(ulong steamId, IDisposable session, PlayerSignIn signIn)
    {
        _state = ConnectionState.Ready;
        _playerId = signIn.PlayerId;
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
            Best = signIn.Best,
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
    /// What a switched connection sends on the channel: round messages, pings, bound (which <see cref="AttachChannel"/>
    /// enqueues itself, before the switch) and non-closing errors. Every error posted here answers a request; an error
    /// that closes the connection goes straight to the outbox, so always over WSS.
    /// </summary>
    private static bool TravelsOnChannel(RankedServerMessage message) =>
        message is RoundStartingMessage or TargetSpawnedMessage or TargetChangedMessage or ShotDecidedMessage
            or RoundEndedMessage or PingMessage or BoundMessage or ServerErrorMessage;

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

    private void BeginCloseLocked(string? errorCode, string detail, WebSocketCloseStatus status)
    {
        if (_state == ConnectionState.Closed)
        {
            return;
        }

        if (_state == ConnectionState.Ready)
        {
            // Every close of a signed-in connection comes through here. A replacement has already taken the Steam ID, and keeps it.
            _registry.SignOut(_steamId!.Value, this);
        }

        _state = ConnectionState.Closed;
        _closeStatus = status;
        _closeReason = errorCode is null ? $"connection lost: {detail}" : $"{errorCode}: {detail}";
        AbortRoundLocked(CloseReason(errorCode));

        // Still held only by a round whose result the game hasn't acknowledged, and however that wait ends, it ends here;
        // or by one the writer is still saving, which gives it back when it has finished (see OnSavedLocked).
        if (_unsaved is null)
        {
            ReleaseRoundPlaceLocked();
        }
        if (errorCode is not null)
        {
            string message = detail.Length > PayloadLimits.MaxMessageLength ? detail[..PayloadLimits.MaxMessageLength] : detail;
            _outbox.TryPost(RankedCodec.Encode(new ServerErrorMessage { Code = errorCode, Message = message }));
        }

        _outbox.Complete();

        // The channel and the connection end together, and an unspent token dies with its connection.
        _channelTokens?.Revoke(this);
        if (_channel is { } channel)
        {
            _channel = null;
            if (_switched)
            {
                // One last send, best effort, so a round this close aborted still has its roundEnded reach the game.
                channel.Flush(ServerClock.NowUs);
            }

            channel.Session.Close(ConnectionClosedReason);
        }

        _closing.TrySetResult();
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
