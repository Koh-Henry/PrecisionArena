using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public enum RankedConnectionState
{
    Disconnected,
    Connecting,
    SigningIn,
    Ready,
    Closed,
}

/// <summary>
/// Signs in to the ranked server and then carries messages for the frame loop. Pings are answered on the network
/// task so a stalled frame loop cannot inflate the server RTT measurement; every other message is queued.
/// </summary>
public sealed class RankedConnection : IDisposable
{
    public static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(15);

    private readonly IRankedTransport _transport;
    private readonly object _gate = new();
    private readonly object _closeGate = new();
    private readonly ConcurrentQueue<(RankedServerMessage Message, long ReceiptUs)> _inbox = new();
    private readonly ConcurrentQueue<RankedServerMessage> _lobbyInbox = new();
    private readonly Channel<RankedClientMessage> _outbox = Channel.CreateUnbounded<RankedClientMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _lifetime = new();
    private bool _lobbyClaimed;
    private TaskCompletionSource<WelcomeMessage>? _welcome;
    private ISteamIdentity? _identity;
    private ulong _expectedSteamId;
    private RankedConnectionState _state;
    private WelcomeMessage? _welcomeMessage;
    private string? _closeReason;
    private RankedTransportFailure _transportFailure;
    private int _lastRttMs;
    private bool _hasRttSample;
    private int _disposed;

    /// <summary>Takes ownership of the transport, which timestamps each received message.</summary>
    public RankedConnection(IRankedTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        try
        {
            _transport.Received += OnReceived;
            _transport.Closed += OnClosed;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public RankedConnectionState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public WelcomeMessage? Welcome
    {
        get
        {
            lock (_gate)
            {
                return _welcomeMessage;
            }
        }
    }

    public int LastRttMs => Volatile.Read(ref _lastRttMs);

    public bool HasRttSample => Volatile.Read(ref _hasRttSample);

    public string? CloseReason
    {
        get
        {
            lock (_gate)
            {
                return _closeReason;
            }
        }
    }

    public RankedTransportFailure TransportFailure
    {
        get
        {
            lock (_gate)
            {
                return _transportFailure;
            }
        }
    }

    public async Task<WelcomeMessage> SignInAsync(RankedServerEndpoint endpoint, ISteamIdentity identity, string buildId, string protectionStatus, CancellationToken cancellationToken)
    {
        TaskCompletionSource<WelcomeMessage> welcome;
        lock (_gate)
        {
            if (_state != RankedConnectionState.Disconnected)
            {
                throw new InvalidOperationException("The connection can sign in only once.");
            }

            _state = RankedConnectionState.Connecting;
            welcome = _welcome = new TaskCompletionSource<WelcomeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // Fetch the ticket before connecting: if Steam cannot give one there is nothing to cancel and no socket to tear down.
        string ticket;
        try
        {
            ticket = Convert.ToHexStringLower(await identity.GetTicketAsync(cancellationToken).ConfigureAwait(false));
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The ticket request may still be pending with Steam, so cancel it as sign-in ends.
            Close("sign-in cancelled");
            identity.CancelTicket();
            Dispose();
            throw;
        }
        catch (Exception e)
        {
            string code = e switch
            {
                SteamSignedOutException => RankedSignInException.SignedOut,
                RankedEnvironmentException platform => platform.Code,
                _ => RankedSignInException.TicketFailed,
            };
            Close(code);
            Dispose();
            throw new RankedSignInException(code, "Could not get a Steam ticket.");
        }

        lock (_gate)
        {
            _identity = identity;
        }

        using var timeout = new CancellationTokenSource(SignInTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            try
            {
                await _transport.ConnectAsync(endpoint, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
            }
            catch (RankedPinMismatchException)
            {
                throw new RankedSignInException(RankedSignInException.PinMismatch, "the server's key does not match the pin");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new RankedSignInException(RankedSignInException.ConnectionFailed, "Could not connect to the ranked server: " + e.Message);
            }

            ulong steamId = identity.SteamId;
            lock (_gate)
            {
                if (_state == RankedConnectionState.Connecting)
                {
                    _expectedSteamId = steamId;
                    _state = RankedConnectionState.SigningIn;
                }
            }

            _ = Task.Run(SendLoopAsync);
            Post(new HelloMessage
            {
                ProtocolVersion = RankedProtocol.Version,
                BuildId = buildId,
                ProtectionStatus = protectionStatus,
                SteamId = steamId,
                Ticket = ticket,
            });
            return await welcome.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Close("sign-in timed out");
            throw new RankedSignInException(RankedSignInException.TimedOut, "The ranked server did not answer in time.");
        }
        catch (OperationCanceledException)
        {
            Close("sign-in cancelled");
            throw;
        }
        catch (RankedSignInException e)
        {
            Close("sign-in failed: " + e.Code);
            throw;
        }
    }

    /// <summary>Never blocks: a background loop sends in order.</summary>
    public void Post(RankedClientMessage message) => _outbox.Writer.TryWrite(message);

    // One reader and one request sequence for the lifetime of this sign-in.
    internal void ClaimLobbyInbox()
    {
        lock (_gate)
        {
            if (_lobbyClaimed)
                throw new InvalidOperationException("This connection already has a leaderboard client.");
            _lobbyClaimed = true;
        }
    }

    public bool TryDequeueLobby(out RankedServerMessage message) => _lobbyInbox.TryDequeue(out message!);

    public bool TryDequeue(out RankedServerMessage message, out long receiptUs)
    {
        if (_inbox.TryDequeue(out var item))
        {
            message = item.Message;
            receiptUs = item.ReceiptUs;
            return true;
        }

        message = null!;
        receiptUs = 0;
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Close("disposed");
        _transport.Received -= OnReceived;
        _transport.Closed -= OnClosed;
        _lifetime.Cancel();
        _transport.Dispose();
        _lifetime.Dispose();
    }

    private void OnReceived(RankedServerMessage message, long receiptUs)
    {
        switch (message)
        {
            case PingMessage ping:
                Volatile.Write(ref _lastRttMs, ping.RttMs);
                Volatile.Write(ref _hasRttSample, true);
                Post(new PongMessage { PingId = ping.PingId });
                return;
            case LeaderboardPageMessage or LeaderboardBusyMessage:
                _lobbyInbox.Enqueue(message);
                return;
            case WelcomeMessage welcome when HandleWelcome(welcome):
                return;
            // The server may refuse right after the upgrade, before ConnectAsync has returned and the state moved on.
            case ServerErrorMessage error when State is RankedConnectionState.Connecting or RankedConnectionState.SigningIn:
                _welcome?.TrySetException(new RankedSignInException(error.Code, error.Message));
                return;
        }

        _inbox.Enqueue((message, receiptUs));
    }

    private bool HandleWelcome(WelcomeMessage welcome)
    {
        lock (_gate)
        {
            if (_state != RankedConnectionState.SigningIn)
            {
                return false;
            }

            if (welcome.SteamId != _expectedSteamId)
            {
                _welcome!.TrySetException(new RankedSignInException(RankedErrorCodes.AuthFailed, "Welcome for a different player."));
            }
            else if (_welcome!.TrySetResult(welcome))
            {
                // Only the first reply can make the connection ready. State and Welcome are read under this lock.
                _welcomeMessage = welcome;
                _state = RankedConnectionState.Ready;
            }
            return true;
        }
    }

    private void OnClosed(string reason)
    {
        Close(reason, _transport.Failure);
        _welcome?.TrySetException(new RankedSignInException(RankedSignInException.ConnectionFailed, "The connection closed: " + reason));
    }

    private void Close(string reason, RankedTransportFailure failure = RankedTransportFailure.None)
    {
        // A transport close can race disposal. Wait for its ticket cancellation before
        // returning to the identity owner, without blocking frame-loop state reads.
        lock (_closeGate)
        {
            ISteamIdentity? identity;
            lock (_gate)
            {
                if (_state == RankedConnectionState.Closed)
                {
                    return;
                }

                _state = RankedConnectionState.Closed;
                _closeReason = reason;
                _transportFailure = failure;
                identity = _identity;
            }

            _outbox.Writer.TryComplete();
            identity?.CancelTicket();
        }
    }

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (var message in _outbox.Reader.ReadAllAsync(_lifetime.Token).ConfigureAwait(false))
            {
                await _transport.SendAsync(message, _lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            OnClosed("send failed: " + e.Message);
        }
    }
}
