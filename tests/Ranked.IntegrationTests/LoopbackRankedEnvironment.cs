using System;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>One pinned loopback host. Every Open gets its own fake Steam session and real transport.</summary>
internal sealed class LoopbackRankedEnvironment(
    TestServer server, ulong player, bool useChannel = true, bool holdTerminal = false, ulong[]? friends = null) : IRankedEnvironment
{
    private ChannelRankedTransport? _channel;
    private TerminalGate? _gate;

    public bool Bound => _channel?.ChannelState == ChannelState.Bound;
    public RoundEndedMessage? HeldTerminal => _gate?.HeldTerminal;

    public RankedConfig ReadConfig() => new(server.Endpoint, "ranked-game-test");

    public IRankedIdentity StartIdentity() => new Identity(new FakeSteamIdentity(player), friends ?? []);

    public IRankedTransport CreateTransport(ISessionClock clock)
    {
        IRankedTransport transport = useChannel
            ? _channel = new ChannelRankedTransport(clock)
            : new WebSocketRankedTransport(clock);

        // Intercept only the original attempt. A reconnect uses the unmodified transport.
        if (!holdTerminal || _gate is not null) return transport;

        _gate = new TerminalGate(transport);
        return _gate;
    }

    public void Disconnect()
    {
        if (_gate?.HeldTerminal is null) throw new InvalidOperationException("No terminal to drop.");
        _gate.Disconnect();
    }

    private sealed class Identity(FakeSteamIdentity ticket, ulong[] friends) : IRankedIdentity
    {
        public ulong SteamId => ticket.SteamId;
        public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => ticket.GetTicketAsync(cancellationToken);
        public void CancelTicket() => ticket.CancelTicket();
        public Task<ulong[]> GetImmediateFriendsAsync(CancellationToken token) => Task.FromResult(friends);
        public Task<string?> GetNameAsync(ulong steamId, CancellationToken token) =>
            Task.FromResult<string?>(steamId == SteamId ? "Player" : "Friend");
        public void Dispose() { }
    }

    private sealed class TerminalGate : IRankedTransport
    {
        private readonly IRankedTransport _inner;
        private volatile RoundEndedMessage? _held;
        private int _disposed;

        public TerminalGate(IRankedTransport inner)
        {
            _inner = inner;
            _inner.Received += OnReceived;
            _inner.Closed += OnClosed;
        }

        public RoundEndedMessage? HeldTerminal => _held;
        public event Action<RankedServerMessage, long>? Received;
        public event Action<string>? Closed;

        public Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken) =>
            _inner.ConnectAsync(endpoint, cancellationToken);

        public Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken) =>
            _inner.SendAsync(message, cancellationToken);

        private void OnReceived(RankedServerMessage message, long receiptUs)
        {
            if (message is RoundEndedMessage end) _held = end;
            else Received?.Invoke(message, receiptUs);
        }

        private void OnClosed(string reason) => Closed?.Invoke(reason);

        public void Disconnect()
        {
            // The real transport disposes silently. Report the loss without forwarding the held reply.
            Dispose();
            OnClosed("connection lost");
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _inner.Received -= OnReceived;
            _inner.Closed -= OnClosed;
            _inner.Dispose();
        }
    }
}
