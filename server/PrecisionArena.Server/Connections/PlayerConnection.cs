using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>
/// One player's WebSocket. Every piece of state is guarded by <see cref="_gate"/>, which the receive loop, the
/// verification and the scheduler's <see cref="OnTick"/> all take; it is never held across an await. Frames go
/// out through the <see cref="Outbox"/>, which the <see cref="SocketPump"/>'s send loop drains to the socket one at a time.
/// </summary>
internal sealed class PlayerConnection : ITickable, IFrameSink
{
    private static readonly TimingRules Timing = TimingRules.V1;
    private static readonly string ServerVersion =
        typeof(PlayerConnection).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly SocketPump _pump;
    private readonly RankedServerOptions _options;
    private readonly IIdentityVerifier _verifier;
    private readonly RoundScheduler _scheduler;
    private readonly ILogger<PlayerConnection> _logger;
    private readonly Outbox _outbox;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly long _openedUs = ServerClock.NowUs;
    private CancellationToken _aborted;

    // Guarded by _gate.
    private ConnectionState _state = ConnectionState.AwaitingHello;
    private ulong? _steamId;
    private bool _accepted;
    private Task? _verification;
    private readonly RttEstimator _rtt = new(Timing.PingWindow);
    private readonly Dictionary<long, long> _pingsInFlight = new();
    private long _nextPingId;
    private long _nextPingUs;
    private long _lastPongUs;
    private WebSocketCloseStatus _closeStatus;
    private string _closeReason = "";

    public PlayerConnection(WebSocket socket, RankedServerOptions options, IIdentityVerifier verifier, RoundScheduler scheduler, ILogger<PlayerConnection> logger)
    {
        _options = options;
        _verifier = verifier;
        _scheduler = scheduler;
        _logger = logger;
        _outbox = new Outbox(options.OutboxCapacity);
        _pump = new SocketPump(socket, _outbox, this, logger);
    }

    private enum ConnectionState { AwaitingHello, Verifying, Ready, Closed }

    /// <summary>Runs the connection until it has closed: <paramref name="stopping"/> closes it with serverShutdown.</summary>
    public async Task RunAsync(CancellationToken stopping, CancellationToken aborted)
    {
        using var abort = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        _aborted = abort.Token;
        _scheduler.Register(this);
        Task sending = _pump.SendLoopAsync(_aborted);
        Task receiving = _pump.ReceiveLoopAsync(_aborted);
        try
        {
            using (stopping.Register(() => Fail(RankedErrorCodes.ServerShutdown, "the server is stopping")))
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
        }
        finally
        {
            EndSession();
            _scheduler.Unregister(this);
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
        }
    }

    private void TickReadyLocked(long nowUs)
    {
        if (nowUs - _lastPongUs > _options.PongTimeoutMs * 1000L)
        {
            LoseLocked($"no pong within {_options.PongTimeoutMs} ms");
            return;
        }

        if (nowUs >= _nextPingUs)
        {
            long pingId = _nextPingId++;
            _pingsInFlight.Add(pingId, nowUs);
            _nextPingUs += Timing.PingIntervalMs * 1000L;
            if (_nextPingUs <= nowUs)
            {
                _nextPingUs = nowUs + Timing.PingIntervalMs * 1000L;
            }

            PostLocked(new PingMessage { PingId = pingId, RttMs = (int)(_rtt.EstimateUs / 1000) });
        }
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
                        OnReadyMessageLocked(decoded.Message!, arrivalUs);
                        break;
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Handling a message failed for player {SteamId}", _steamId);
                FailLocked(RankedErrorCodes.InternalError, "internal error");
            }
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
        byte[] ticket = Convert.FromHexString(hello.Ticket);
        ulong steamId = hello.SteamId;

        // On the thread pool, so the verifier never runs under the lock.
        _verification = Task.Run(() => VerifyAsync(steamId, ticket));
    }

    private void OnReadyMessageLocked(RankedClientMessage message, long arrivalUs)
    {
        switch (message)
        {
            case HelloMessage:
                FailLocked(RankedErrorCodes.ProtocolViolation, "already signed in");
                break;
            case PongMessage pong:
                OnPongLocked(pong, arrivalUs);
                break;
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

        _rtt.Add(new PingSample(sentUs, arrivalUs));
        _lastPongUs = arrivalUs;
    }

    private async Task VerifyAsync(ulong steamId, byte[] ticket)
    {
        string? failure;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_aborted);
            timeout.CancelAfter(_options.VerifyTimeoutMs);
            IdentityVerdict verdict = await _verifier.VerifyAsync(steamId, ticket, timeout.Token).WaitAsync(timeout.Token);
            failure = verdict switch
            {
                IdentityVerdict.Accepted => null,
                IdentityVerdict.Rejected => "the ticket was rejected",
                _ => "the login service is unavailable",
            };
        }
        catch (OperationCanceledException)
        {
            failure = "the login service did not answer in time";
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Verifying player {SteamId} failed", steamId);
            failure = "the login service failed";
        }

        lock (_gate)
        {
            if (_state != ConnectionState.Verifying)
            {
                return;
            }

            if (failure is null)
            {
                AcceptLocked(steamId);
            }
            else
            {
                FailLocked(RankedErrorCodes.AuthFailed, failure);
            }
        }
    }

    private void AcceptLocked(ulong steamId)
    {
        _state = ConnectionState.Ready;
        _accepted = true;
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
            Best = null,
        });
        _lastPongUs = nowUs;
        _nextPingUs = nowUs + Timing.PingIntervalMs * 1000L;
        _logger.LogInformation("Player {SteamId} signed in", steamId);
    }

    private void PostLocked(RankedServerMessage message)
    {
        if (!_outbox.TryPost(RankedCodec.Encode(message)))
        {
            LoseLocked("the outbox overflowed");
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

        _state = ConnectionState.Closed;
        _closeStatus = status;
        _closeReason = errorCode is null ? $"connection lost: {detail}" : $"{errorCode}: {detail}";
        if (errorCode is not null)
        {
            string message = detail.Length > PayloadLimits.MaxMessageLength ? detail[..PayloadLimits.MaxMessageLength] : detail;
            _outbox.TryPost(RankedCodec.Encode(new ServerErrorMessage { Code = errorCode, Message = message }));
        }

        _outbox.Complete();
        _closing.TrySetResult();
    }

    private void EndSession()
    {
        ulong? steamId;
        bool accepted;
        string reason;
        lock (_gate)
        {
            steamId = _steamId;
            accepted = _accepted;
            reason = _closeReason;
        }

        _logger.LogInformation("Player {SteamId} disconnected: {Reason}", steamId, reason);
        if (accepted && steamId is { } id)
        {
            try
            {
                _verifier.End(id);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Ending the login session of player {SteamId} failed", id);
            }
        }
    }
}
