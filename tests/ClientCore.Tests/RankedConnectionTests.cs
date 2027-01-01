using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class RankedConnectionTests
{
    private sealed class StubIdentity(ulong steamId, byte[] ticket) : ISteamIdentity
    {
        public int Cancels { get; private set; }

        public ulong SteamId => steamId;

        public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => Task.FromResult(ticket);

        public void CancelTicket() => Cancels++;
    }

    private static class Fakes
    {
        public static readonly RankedServerEndpoint Endpoint = new("127.0.0.1", 4000, "00");

        public static readonly WelcomeMessage Welcome = new()
        {
            SteamId = 76561198000000001,
            ServerVersion = "s",
            BoardId = "b",
            Timing = new TimingRulesDto { Version = 1, RenderMarginTicks = 2, JitterTicks = 2, CapTicks = 18, MaxAgeTicks = 60, PingIntervalMs = 250, PingWindow = 8 },
            Best = null,
        };

        public static (FakeRankedTransport, RankedConnection) Connection()
        {
            var transport = new FakeRankedTransport();
            return (transport, new RankedConnection(transport));
        }
    }

    private sealed class ThrowingTicketIdentity(Exception failure) : ISteamIdentity
    {
        public int Cancels { get; private set; }

        public ulong SteamId => 76561198000000001;

        public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => Task.FromException<byte[]>(failure);

        public void CancelTicket() => Cancels++;
    }

    private sealed class PendingTicketIdentity(Task<byte[]> ticket) : ISteamIdentity
    {
        public int Cancels { get; private set; }

        public ulong SteamId => 76561198000000001;

        public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken) => ticket.WaitAsync(cancellationToken);

        public void CancelTicket() => Cancels++;
    }

    private static StubIdentity Identity() => new(76561198000000001, new byte[] { 0x0a, 0x0b });

    private static async Task<(FakeRankedTransport, RankedConnection, StubIdentity)> ReadyAsync()
    {
        var (transport, connection) = Fakes.Connection();
        var identity = Identity();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default);
        await transport.NextSentAsync();
        transport.Deliver(Fakes.Welcome);
        await signIn;
        return (transport, connection, identity);
    }

    [Fact]
    public void Failed_connection_setup_releases_the_transport()
    {
        var failure = new InvalidOperationException("cannot subscribe");
        var transport = new FakeRankedTransport { SubscribeFailure = failure };
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => new RankedConnection(transport)));
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task SignIn_sends_hello_with_the_identity_and_claims()
    {
        var (transport, connection) = Fakes.Connection();
        var signIn = connection.SignInAsync(Fakes.Endpoint, new StubIdentity(76561198000000001, new byte[] { 0x0a, 0x0b }), "b1", "none", default);
        var hello = Assert.IsType<HelloMessage>(await transport.NextSentAsync());
        Assert.Equal((RankedProtocol.Version, "b1", "none", 76561198000000001UL, "0a0b"), (hello.ProtocolVersion, hello.BuildId, hello.ProtectionStatus, hello.SteamId, hello.Ticket));
        transport.Deliver(Fakes.Welcome, receiptUs: 5);
        Assert.Same(Fakes.Welcome, await signIn);
        Assert.Equal(RankedConnectionState.Ready, connection.State);
        Assert.Same(Fakes.Welcome, connection.Welcome);
        Assert.False(connection.TryDequeue(out _, out _));
    }

    [Fact]
    public async Task A_welcome_for_a_different_player_never_publishes_ready()
    {
        var (transport, connection) = Fakes.Connection();
        using var owner = connection;
        var identity = Identity();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default);
        var hello = Assert.IsType<HelloMessage>(await transport.NextSentAsync());
        transport.Deliver(Fakes.Welcome with { SteamId = hello.SteamId + 1 });

        Assert.NotEqual(RankedConnectionState.Ready, connection.State);
        Assert.Null(connection.Welcome);
        // A second welcome must not revive a refused sign-in while its continuation is pending.
        transport.Deliver(Fakes.Welcome);
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => signIn.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(RankedErrorCodes.AuthFailed, failure.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Null(connection.Welcome);
        Assert.Equal(1, identity.Cancels);
    }

    [Fact]
    public async Task Old_wire_cannot_award_memory_only_results()
    {
        var clock = new FakeClock();
        var transport = new FakeRankedTransport();
        using var connection = new RankedConnection(transport);
        using var session = new RankedSessionClient(connection, clock);
        var ends = new List<SessionResultDto>();
        session.Completed += ends.Add;
        SessionError? refused = null;
        session.Failed += error => refused = error;
        var identity = Identity();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default);
        var hello = Assert.IsType<HelloMessage>(await transport.NextSentAsync());
        Assert.Equal(3, hello.ProtocolVersion);
        transport.Deliver(new ServerErrorMessage { Code = "versionMismatch", Message = "protocol version 3 is not 2" });

        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => signIn);
        session.Start(new SessionStartRequest { SchemaVersion = 1, RulesetId = "chaos_click_v1", InputCategory = "bot", CustomRules = null });
        session.Pump();
        Assert.Equal("versionMismatch", failure.Code);
        Assert.Equal(SessionErrorCodes.NotSignedIn, refused?.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Null(connection.Welcome);
        Assert.Single(transport.Sent);
        Assert.Equal(1, identity.Cancels);
        Assert.Empty(ends);
    }

    [Fact]
    public async Task SignIn_fails_with_the_server_error_code()
    {
        var (transport, connection) = Fakes.Connection();
        var identity = Identity();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default);
        await transport.NextSentAsync();
        transport.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.AuthFailed, Message = "no" });
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => signIn);
        Assert.Equal("authFailed", failure.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal(1, identity.Cancels);
        transport.Close("server closed");
        Assert.Equal(1, identity.Cancels);
    }

    [Fact]
    public async Task SignIn_with_a_wrong_pin_fails_with_pinMismatch()
    {
        var (transport, connection) = Fakes.Connection();
        transport.ConnectFailure = new RankedPinMismatchException();
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(Fakes.Endpoint, Identity(), "b1", "none", default));
        Assert.Equal(RankedSignInException.PinMismatch, failure.Code);
        Assert.Equal("the server's key does not match the pin", failure.Message);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task SignIn_fails_when_the_transport_cannot_connect()
    {
        var (transport, connection) = Fakes.Connection();
        transport.ConnectFailure = new InvalidOperationException("refused");
        var identity = Identity();
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default));
        Assert.Equal(RankedSignInException.ConnectionFailed, failure.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal(1, identity.Cancels);
    }

    [Theory]
    [InlineData(true, "signedOut")]
    [InlineData(false, "ticketFailed")]
    public async Task SignIn_fails_and_releases_the_transport_when_the_ticket_cannot_be_obtained(bool signedOut, string code)
    {
        var (transport, connection) = Fakes.Connection();
        var identity = new ThrowingTicketIdentity(signedOut
            ? new SteamSignedOutException()
            : new InvalidOperationException("Steam is signed out. Sign in to Steam, then try again."));
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default));
        Assert.Equal(code, failure.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.True(transport.Disposed);
        Assert.Empty(transport.Sent);

        // The ticket is fetched before connecting; none was obtained, so there is none to cancel.
        Assert.Equal(0, identity.Cancels);
    }

    [Fact]
    public async Task Ticket_dispatch_preserves_the_environment_code_and_releases_the_unused_transport()
    {
        var (transport, connection) = Fakes.Connection();
        var identity = new ThrowingTicketIdentity(new RankedEnvironmentException(RankedEnvironmentException.AuthenticationUnavailable));
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() =>
            connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default));

        Assert.Equal(RankedEnvironmentException.AuthenticationUnavailable, failure.Code);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.True(transport.Disposed);
        Assert.Equal(0, identity.Cancels);
    }

    [Fact]
    public async Task SignIn_fails_when_the_transport_closes_before_the_welcome()
    {
        var (transport, connection) = Fakes.Connection();
        var identity = Identity();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", default);
        await transport.NextSentAsync();
        transport.Close("socket closed");
        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => signIn);
        Assert.Equal(RankedSignInException.ConnectionFailed, failure.Code);
        Assert.Equal(1, identity.Cancels);
    }

    [Fact]
    public async Task SignIn_is_cancelled_by_the_token_and_cancels_the_ticket()
    {
        var (transport, connection) = Fakes.Connection();
        var identity = Identity();
        using var cts = new CancellationTokenSource();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", cts.Token);
        await transport.NextSentAsync();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signIn);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal(1, identity.Cancels);
    }

    [Fact]
    public async Task SignIn_waits_for_the_ticket_before_connecting()
    {
        var (transport, connection) = Fakes.Connection();
        var ticket = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var owner = connection;
        var ticketReadyAtConnect = new List<bool>();
        transport.OnConnect = () => ticketReadyAtConnect.Add(ticket.Task.IsCompletedSuccessfully);
        var signIn = connection.SignInAsync(Fakes.Endpoint, new PendingTicketIdentity(ticket.Task), "b1", "none", default);
        Assert.Empty(transport.Sent);

        ticket.SetResult(new byte[] { 0x0a, 0x0b });
        var hello = Assert.IsType<HelloMessage>(await transport.NextSentAsync());
        Assert.True(Assert.Single(ticketReadyAtConnect));
        Assert.Equal("0a0b", hello.Ticket);
        transport.Deliver(Fakes.Welcome);
        Assert.Same(Fakes.Welcome, await signIn);
    }

    [Fact]
    public async Task SignIn_cancelled_while_waiting_for_the_ticket_never_connects()
    {
        var (transport, connection) = Fakes.Connection();
        var ticket = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var identity = new PendingTicketIdentity(ticket.Task);
        bool connected = false;
        transport.OnConnect = () => connected = true;
        using var cts = new CancellationTokenSource();
        var signIn = connection.SignInAsync(Fakes.Endpoint, identity, "b1", "none", cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signIn.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(connected);
        Assert.Empty(transport.Sent);
        Assert.True(transport.Disposed);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal(1, identity.Cancels);
    }

    [Fact]
    public async Task Pings_are_answered_on_the_network_task_without_a_pump()
    {
        var (transport, connection, _) = await ReadyAsync();
        Assert.False(connection.HasRttSample);
        await Task.Run(() => transport.Deliver(new PingMessage { PingId = 6, RttMs = 0 }, 8));
        Assert.Equal(6, Assert.IsType<PongMessage>(await transport.NextSentAsync()).PingId);
        Assert.True(connection.HasRttSample);
        Assert.Equal(0, connection.LastRttMs);

        await Task.Run(() => transport.Deliver(new PingMessage { PingId = 7, RttMs = 42 }, 9));
        var pong = Assert.IsType<PongMessage>(await transport.NextSentAsync());
        Assert.Equal(7, pong.PingId);
        Assert.False(connection.TryDequeue(out _, out _));
        Assert.Equal(42, connection.LastRttMs);
    }

    [Fact]
    public async Task Other_messages_queue_in_order_with_their_receipt_time()
    {
        var (transport, connection, _) = await ReadyAsync();
        var starting = new RoundStartingMessage { RoundId = 1, CountdownMs = 3000, RulesHash = "h" };
        var error = new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "m" };
        transport.Deliver(starting, 100);
        transport.Deliver(new PingMessage { PingId = 1, RttMs = 5 }, 150);
        transport.Deliver(error, 200);

        Assert.True(connection.TryDequeue(out var first, out var firstUs));
        Assert.Same(starting, first);
        Assert.Equal(100, firstUs);
        Assert.True(connection.TryDequeue(out var second, out var secondUs));
        Assert.Same(error, second);
        Assert.Equal(200, secondUs);
        Assert.False(connection.TryDequeue(out _, out _));
    }

    [Fact]
    public async Task Post_sends_in_order_after_sign_in()
    {
        var (transport, connection, _) = await ReadyAsync();
        connection.Post(new StartRoundMessage());
        connection.Post(new StopRoundMessage { RoundId = 1, Reason = RankedStopReasons.Menu });
        Assert.IsType<StartRoundMessage>(await transport.NextSentAsync());
        Assert.IsType<StopRoundMessage>(await transport.NextSentAsync());
    }

    [Fact]
    public async Task A_server_close_marks_the_connection_closed_and_cancels_the_ticket()
    {
        var (transport, connection, identity) = await ReadyAsync();
        transport.Close("bye");
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal("bye", connection.CloseReason);
        Assert.Equal(1, identity.Cancels);
        connection.Post(new StartRoundMessage());
        connection.Dispose();
        Assert.Equal(1, identity.Cancels);
        Assert.True(transport.Disposed);
    }

    [Theory]
    [InlineData(RankedErrorCodes.Busy)]
    [InlineData(RankedErrorCodes.ServerShutdown)]
    public async Task An_error_that_arrives_before_connect_returns_fails_the_sign_in_with_its_code(string code)
    {
        var (transport, connection) = Fakes.Connection();
        transport.OnConnect = () =>
        {
            transport.Deliver(new ServerErrorMessage { Code = code, Message = "refused" });
            transport.Close("server closed");
        };

        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(Fakes.Endpoint, Identity(), "b1", "none", default));

        Assert.Equal(code, failure.Code);
    }
}
