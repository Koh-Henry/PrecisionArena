using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using Xunit;
using static PrecisionArena.ClientCore.Tests.ScriptedRankedEnvironment;

namespace PrecisionArena.ClientCore.Tests;

public sealed class RankedCoordinatorTests
{
    [Fact]
    public async Task Each_open_freezes_the_current_claim_before_starting_the_sign_in_worker()
    {
        var environment = new ScriptedRankedEnvironment();
        string claim = "checking";
        await using var app = new RankedCoordinator(environment, new FakeClock(), () => claim);
        app.Open();
        claim = "files_changed";
        var first = await environment.NextHelloAsync("checking");
        first.Deliver(Welcome);
        await PumpUntilAsync(app, RankedView.Lobby);
        app.Open();
        await environment.NextHelloAsync("files_changed");
    }

    private const string Raw = "private native path / socket diagnostic / ticket";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("config")]
    [InlineData("init")]
    [InlineData("ticket")]
    [InlineData("welcome")]
    public async Task Cancelled_sign_in_cannot_replace_practice(string step)
    {
        using var gate = new Gate();
        var environment = new ScriptedRankedEnvironment
        {
            Read = step == "config" ? gate.Hold : null,
            Start = step == "init" ? gate.Hold : null,
            Ticket = _ =>
            {
                // A native request that finishes successfully despite cancellation.
                if (step == "ticket") gate.Hold();
                return Task.FromResult<byte[]>([1, 2]);
            },
        };
        var app = environment.CreateCoordinator();
        app.Pump();
        Assert.Equal(0, environment.ConfigReads);
        app.Open();
        Assert.Equal(RankedView.SigningIn, app.View);
        long id = app.AttemptId;
        FakeRankedTransport? server = null;
        if (step == "welcome")
        {
            server = await environment.NextHelloAsync();
        }
        else
        {
            await gate.Reached;
        }

        app.Leave();
        Assert.True(app.AttemptId > id);
        Assert.Equal(RankedView.Closed, app.View);
        var lateRoutes = new List<RankedView>();
        app.Changed += () => lateRoutes.Add(app.View);
        app.Leave();
        gate.Release();
        server?.Deliver(Welcome);
        app.Pump();
        await app.DisposeAsync().AsTask().WaitAsync(Timeout);
        app.Pump();

        Assert.Equal(RankedView.Closed, app.View);
        Assert.Empty(lateRoutes);
        Assert.Null(app.Notice);
        Assert.Equal(step == "config" ? 0 : 1, environment.PeakIdentities);
        Assert.Equal(0, environment.LiveIdentities);
        Assert.Equal(step is "ticket" or "welcome" ? 1 : 0, environment.Transports);
        Assert.Equal(environment.Transports, environment.TransportDisposals);
        if (step is "ticket" or "welcome")
        {
            Assert.Equal(["start", "cancel", "shutdown"], environment.Lifecycle);
        }
        if (step != "welcome") Assert.Null(environment.ConnectedTo);
    }

    [Fact]
    public async Task Retry_waits_for_native_shutdown_and_ignores_the_previous_welcome()
    {
        using var gate = new Gate();
        var environment = new ScriptedRankedEnvironment { Shutdown = gate.Hold };
        await using var app = environment.CreateCoordinator();
        app.Open();
        var first = await environment.NextHelloAsync();
        first.Deliver(Welcome);
        long old = app.AttemptId;
        environment.Lifecycle.Clear();
        app.Open();
        Assert.True(app.AttemptId > old);
        await gate.Reached;
        app.Pump();
        Assert.Equal(RankedView.SigningIn, app.View);
        Assert.True(first.Disposed);
        Assert.Equal(1, environment.ConfigReads);
        gate.Release();

        var next = await environment.NextHelloAsync();
        Assert.Equal(["cancel", "shutdown", "start"], environment.Lifecycle);
        Assert.Equal(1, environment.PeakIdentities);
        app.Pump();
        Assert.Equal(RankedView.SigningIn, app.View);
        first.Deliver(new ServerErrorMessage { Code = "replaced", Message = Raw });
        next.Deliver(Welcome);
        await PumpUntilAsync(app, RankedView.Lobby);
        Assert.Null(app.Notice);
    }

    [Fact]
    public async Task Quit_during_native_start_is_idempotent_and_waits_for_late_cleanup()
    {
        using var gate = new Gate();
        var environment = new ScriptedRankedEnvironment { Start = gate.Hold };
        var app = environment.CreateCoordinator();
        app.Open();
        await gate.Reached;
        app.Open();
        var quit = app.DisposeAsync().AsTask();
        var repeated = app.DisposeAsync().AsTask();
        Assert.False(quit.IsCompleted);
        Assert.False(repeated.IsCompleted);
        Assert.Equal(RankedView.Closed, app.View);
        gate.Release();
        await Task.WhenAll(quit, repeated).WaitAsync(Timeout);
        app.Pump();
        app.Open();
        Assert.Equal(RankedView.Closed, app.View);
        Assert.Equal(["start", "shutdown"], environment.Lifecycle);
        Assert.Equal(1, environment.ConfigReads);
        Assert.Equal(0, environment.Transports);
    }

    [Fact]
    public async Task Retry_waits_for_an_in_flight_ticket_cancel_on_the_transport_thread()
    {
        using var gate = new Gate();
        var environment = new ScriptedRankedEnvironment { Cancel = gate.Hold };
        await using var app = environment.CreateCoordinator();
        app.Open();
        var server = await environment.NextHelloAsync();
        server.Deliver(Welcome);
        await PumpUntilAsync(app, RankedView.Lobby);
        var close = Task.Run(() => server.Close(Raw));
        await gate.Reached;
        app.Open();
        Assert.Equal(RankedView.SigningIn, app.View);
        gate.Release();
        await close.WaitAsync(Timeout);
        await environment.NextHelloAsync();

        Assert.Equal(["start", "cancel", "shutdown", "start"], environment.Lifecycle);
        Assert.Equal(1, environment.PeakIdentities);
    }

    [Fact]
    public async Task A_failed_cancellation_callback_cannot_strand_the_next_attempt()
    {
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var environment = new ScriptedRankedEnvironment
        {
            Ticket = token =>
            {
                if (++attempts > 1) return Task.FromResult<byte[]>([1, 2]);
                token.Register(() => throw new InvalidOperationException(Raw));
                registered.SetResult();
                return new TaskCompletionSource<byte[]>().Task.WaitAsync(token);
            },
        };
        await using var app = environment.CreateCoordinator();
        app.Open();
        await registered.Task.WaitAsync(Timeout);
        app.Open();
        var next = await environment.NextHelloAsync();
        next.Deliver(Welcome);
        await PumpUntilAsync(app, RankedView.Lobby);
        Assert.Null(app.Notice);
        Assert.Equal(["start", "cancel", "shutdown", "start"], environment.Lifecycle);
    }

    [Fact]
    public async Task Only_the_main_pump_can_accept_a_welcome_or_a_session_error()
    {
        var clock = new CountingClock();
        var environment = new ScriptedRankedEnvironment();
        await using var app = environment.CreateCoordinator(clock);
        app.Open();
        var server = await environment.NextHelloAsync();
        var changes = new List<(int Thread, RankedView View)>();
        app.Changed += () => changes.Add((Environment.CurrentManagedThreadId, app.View));
        await Task.Run(() => server.Deliver(Welcome));
        Assert.Equal(RankedView.SigningIn, app.View);
        Assert.Empty(changes);
        using var timeout = new CancellationTokenSource(Timeout);
        int main;
        do
        {
            await Task.Delay(1, timeout.Token);
            main = Environment.CurrentManagedThreadId;
            app.Pump();
        }
        while (app.View == RankedView.SigningIn);
        Assert.Equal((main, RankedView.Lobby), Assert.Single(changes));
        changes.Clear();

        await Task.Run(() =>
        {
            server.Deliver(new ServerErrorMessage { Code = "replaced", Message = Raw });
            server.Close(Raw);
        });
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.Empty(changes);
        int reads = clock.Reads;
        app.Pump();
        Assert.Equal(reads + 1, clock.Reads);
        Assert.Equal((Environment.CurrentManagedThreadId, RankedView.Problem), Assert.Single(changes));
        Assert.Equal("Signed in elsewhere.", app.Notice!.Title);
        app.Pump();
        Assert.Single(changes);
    }

    [Theory]
    [InlineData("missing", "Ranked server configuration is missing or invalid.", true)]
    [InlineData("invalid", "Ranked server configuration is missing or invalid.", true)]
    [InlineData("missingRuntime", "Steam files are missing or incompatible.", true)]
    [InlineData("steamClosed", "Open Steam and sign in to play Ranked.", true)]
    [InlineData("signedOut", "Open Steam and sign in to play Ranked.", true)]
    [InlineData("connectionFailed", "Couldn’t reach the ranked server.", true)]
    [InlineData("timedOut", "Couldn’t reach the ranked server.", true)]
    [InlineData("ticketFailed", "Steam authentication is unavailable.", true)]
    [InlineData("authenticationUnavailable", "Steam authentication is unavailable.", true)]
    [InlineData("authFailed", "Steam authentication is unavailable.", true)]
    [InlineData("busy", "Ranked server full.", true)]
    [InlineData("blocked", "Ranked access is blocked.", false)]
    [InlineData("replaced", "Signed in elsewhere.", true)]
    [InlineData("serverShutdown", "Ranked server is stopping.", true)]
    [InlineData("versionMismatch", "Your game is out of date.", false)]
    [InlineData("pinMismatch", "The server key doesn’t match this build.", false)]
    public async Task Failures_are_typed_and_private(string code, string title, bool retry)
    {
        var environment = new ScriptedRankedEnvironment
        {
            Read = () =>
            {
                if (code == "missing") throw new FileNotFoundException(Raw);
                if (code == "invalid") throw new InvalidDataException(Raw);
            },
            Start = () =>
            {
                if (code is "missingRuntime" or "steamClosed" or "authenticationUnavailable")
                    throw new RankedEnvironmentException(code);
            },
            Ticket = _ => code switch
            {
                "signedOut" => throw new SteamSignedOutException(),
                "ticketFailed" => throw new TimeoutException(Raw),
                _ => Task.FromResult<byte[]>([1, 2]),
            },
            ConnectFailure = code switch
            {
                "connectionFailed" => new IOException(Raw),
                "timedOut" => new OperationCanceledException(Raw),
                "pinMismatch" => new RankedPinMismatchException(),
                _ => null,
            },
        };
        var app = environment.CreateCoordinator();
        app.Open();
        if (code is "authFailed" or "busy" or "blocked" or "replaced" or "serverShutdown" or "versionMismatch")
        {
            var server = await environment.NextHelloAsync();
            server.Deliver(new ServerErrorMessage { Code = code, Message = Raw });
        }

        await PumpUntilAsync(app, RankedView.Problem);
        var notice = Assert.IsType<RankedNotice>(app.Notice);
        Assert.Equal(title, notice.Title);
        Assert.Equal(retry, notice.Retry);
        Assert.DoesNotContain(Raw, notice.Detail);
        if (code is "missing" or "invalid")
        {
            Assert.Empty(environment.Lifecycle);
            Assert.Equal(0, environment.Transports);
        }
        app.Leave();
        app.Leave();
        await app.DisposeAsync();
        Assert.Null(app.Notice);
        Assert.Equal(RankedView.Closed, app.View);
        Assert.Equal(0, environment.LiveIdentities);
        Assert.Equal(environment.Transports, environment.TransportDisposals);
    }

    [Fact]
    public async Task A_synthetic_unknown_error_uses_the_private_fallback_notice()
    {
        var environment = new ScriptedRankedEnvironment();
        await using var app = environment.CreateCoordinator();
        app.Open();
        var server = await environment.NextHelloAsync();
        // This bypasses the wire decoder, which refuses unknown codes.
        server.Deliver(new ServerErrorMessage { Code = "unknown", Message = Raw });
        await PumpUntilAsync(app, RankedView.Problem);
        Assert.Equal(new RankedNotice("Couldn’t reach the ranked server.", "Check your connection and try again.", true), app.Notice);
    }

    [Fact]
    public void Unknown_server_error_codes_are_rejected_on_the_wire()
    {
        var decoded = RankedCodec.DecodeServer("""{"type":"error","code":"unknown","message":"refused"}"""u8);
        Assert.False(decoded.Ok);
        Assert.Null(decoded.Message);
        Assert.Equal("Code unknown", decoded.Error);
    }

    [Theory]
    [InlineData(RankedEnvironmentException.MissingRuntime)]
    [InlineData(RankedEnvironmentException.SteamClosed)]
    [InlineData(RankedEnvironmentException.AuthenticationUnavailable)]
    public async Task A_platform_failure_during_ticket_dispatch_has_the_same_notice_as_at_startup(string code)
    {
        var startup = new ScriptedRankedEnvironment { Start = () => throw new RankedEnvironmentException(code) };
        await using var first = startup.CreateCoordinator();
        first.Open();
        await PumpUntilAsync(first, RankedView.Problem);

        var ticket = new ScriptedRankedEnvironment { Ticket = _ => Task.FromException<byte[]>(new RankedEnvironmentException(code)) };
        await using var second = ticket.CreateCoordinator();
        second.Open();
        await PumpUntilAsync(second, RankedView.Problem);

        Assert.Equal(Assert.IsType<RankedNotice>(first.Notice), second.Notice);
        Assert.Null(ticket.ConnectedTo);
        Assert.Equal(1, ticket.TransportDisposals);
        Assert.Equal(["start", "shutdown"], ticket.Lifecycle);
    }

    [Theory]
    [InlineData("beforeFirstFrame")]
    [InlineData("lobby")]
    [InlineData("starting")]
    [InlineData("stopping")]
    public async Task Channel_pin_mismatch_after_welcome_shows_the_key_warning_without_retry(string stage)
    {
        var environment = new ScriptedRankedEnvironment();
        await using var app = environment.CreateCoordinator();
        FakeRankedTransport server;
        if (stage == "beforeFirstFrame")
        {
            app.Open();
            server = await environment.NextHelloAsync();
            server.Deliver(Welcome);
        }
        else
        {
            server = stage == "lobby" ? await environment.OpenLobbyAsync(app) : await environment.PlayAsync(app);
            if (stage == "stopping") app.Interrupt(StopReason.Menu);
        }
        server.Close(Raw, RankedTransportFailure.PinMismatch);
        await PumpUntilAsync(app, RankedView.Problem);

        Assert.Equal(RankedView.Problem, app.View);
        Assert.Equal(new RankedNotice("The server key doesn’t match this build.", "Check that you have the correct build.", false), app.Notice);
    }

    [Fact]
    public async Task Welcome_for_another_player_never_opens_the_lobby()
    {
        var environment = new ScriptedRankedEnvironment();
        await using var app = environment.CreateCoordinator();
        app.Open();
        var server = await environment.NextHelloAsync();
        server.Deliver(Welcome with { SteamId = Player + 1 });
        await PumpUntilAsync(app, RankedView.Problem);
        Assert.Equal("Steam authentication is unavailable.", app.Notice!.Title);
    }

    private sealed class CountingClock : ISessionClock
    {
        public int Reads { get; private set; }
        public long NowMicroseconds => Reads++;
    }

    private sealed class Gate : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => _reached.Task.WaitAsync(Timeout);

        public void Hold()
        {
            _reached.TrySetResult();
            if (!_release.Wait(Timeout)) throw new TimeoutException();
        }

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
