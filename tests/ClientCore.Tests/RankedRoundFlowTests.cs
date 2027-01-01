using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using Xunit;
using static PrecisionArena.ClientCore.Tests.ScriptedRankedEnvironment;

namespace PrecisionArena.ClientCore.Tests;

public sealed class RankedRoundFlowTests
{
    private const string Raw = "private server detail";
    private readonly ScriptedRankedEnvironment _environment = new();
    private readonly FakeClock _clock = new();

    [Fact]
    public async Task Double_play_starts_fixed_chaos_once()
    {
        await using var app = NewApp();
        Assert.False(app.Play());
        var server = await _environment.OpenLobbyAsync(app);
        Assert.False(app.Play());
        var query = await AnswerBoardAsync(app, server);
        Assert.True(app.Play());
        Assert.False(app.Play());
        Assert.IsType<StartRoundMessage>(await server.NextSentAsync());
        Assert.Equal(RankedView.Round, app.View);
        var round = app.Round;
        var request = round.Request;
        Assert.Equal("chaos_click_v1", request.RulesetId);
        Assert.Null(request.CustomRules);
        Assert.Equal("mouse", request.InputCategory);
        Assert.Equal(SessionPhase.Preparing, round.Phase);
        Assert.False(round.CanShoot);
        app.ShowBoard();
        app.Refresh();
        server.Deliver(new LeaderboardBusyMessage { RequestId = query.RequestId });
        app.Pump();
        Assert.Equal(RankedView.Round, app.View);
        Assert.Null(app.Notice);
        Assert.Equal(SessionStates.Preparing, round.Presented!.State);

        app.Interrupt(StopReason.Restart);
        Assert.False(app.Play());
        Assert.True(round.Stopping);
        await CheckOutboxAsync(server);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
    }

    [Fact]
    public async Task Countdown_and_hidden_targets_do_not_allow_input()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        var round = app.Round;
        server.Deliver(Starting() with { CountdownMs = 1500 });
        app.Pump();
        Assert.Equal(2, round.CountdownSeconds);
        _clock.NowMicroseconds = 500_000;
        app.Pump();
        Assert.Equal(1, round.CountdownSeconds);
        _clock.NowMicroseconds = 1_500_000;
        app.Pump();
        Assert.Null(round.CountdownSeconds);
        Assert.False(round.CanShoot);

        server.Deliver(Spawn(), _clock.NowMicroseconds);
        app.Pump();
        Assert.Equal(SessionPhase.Running, round.Phase);
        Assert.False(round.CanShoot);
        _clock.NowMicroseconds += 16_667;
        app.Pump();
        Assert.True(round.CanShoot);
        var snapshot = round.Presented!;
        var target = Assert.Single(snapshot.Targets);
        round.Session.SubmitShot(new ShotRequest
        {
            RoundId = snapshot.RoundId, LastSnapshotId = snapshot.SnapshotId, Sequence = 1,
            CallbackTimestampUs = _clock.NowMicroseconds, X = target.Cx, Y = target.Cy,
        });
        app.Pump();
        var shot = Assert.IsType<ShotMessage>(await server.NextSentAsync());
        Assert.Equal((0L, 1), (shot.RoundId, shot.TargetId));
        Assert.False(round.CanShoot);
        Assert.Empty(round.Presented!.Targets);
        Assert.Equal(0, round.Presented.Hits);
    }

    [Fact]
    public async Task Restart_before_the_id_requires_the_matching_abort_and_starts_only_once()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        var session = app.Round.Session;
        app.Interrupt(StopReason.Restart);
        app.Interrupt(StopReason.Restart);
        server.Deliver(Starting());
        server.Deliver(Abort("restart") with { RoundId = 42 });
        app.Pump();
        var stop = Assert.IsType<StopRoundMessage>(await server.NextSentAsync());
        Assert.Equal((0L, "restart"), (stop.RoundId, stop.Reason));
        Assert.True(app.Round.Stopping);
        Assert.False(app.Play());
        Assert.Null(app.Round.CountdownSeconds);
        _clock.NowMicroseconds = 10_000_000;
        server.Deliver(Abort("restart"));
        app.Pump();
        Assert.IsType<StartRoundMessage>(await server.NextSentAsync());
        Assert.Same(session, app.Round.Session);
        Assert.Equal(RankedView.Round, app.View);
        Assert.Equal(SessionPhase.Preparing, app.Round.Phase);
        Assert.False(app.Round.Stopping);
        Assert.False(app.Round.Interrupted);
        Assert.Null(app.Round.Presented);
        Assert.Null(app.Official);

        server.Deliver(Starting(1));
        server.Deliver(End());
        app.Pump();
        Assert.Equal(SessionPhase.Countdown, app.Round.Phase);
        Assert.Null(app.Official);
        await CheckOutboxAsync(server);
        Assert.Single(server.Sent.OfType<StopRoundMessage>());
        Assert.Equal(2, server.Sent.OfType<StartRoundMessage>().Count());
    }

    [Theory]
    [InlineData(StopReason.Menu, "menu", "stopped")]
    [InlineData(StopReason.FocusLoss, "focusLoss", "focus")]
    [InlineData(StopReason.DisplayChange, "displayChange", "display")]
    public async Task First_stop_blocks_shots_and_abort_refreshes_without_erasing_the_best(
        StopReason first, string reason, string explanation)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Run(app, server);
        app.Interrupt(first);
        app.Interrupt(StopReason.Restart);
        Assert.True(app.Round.Stopping);
        Assert.False(app.Round.CanShoot);
        Assert.Empty(app.Round.Presented!.Targets);
        Assert.False(app.Play());
        server.Deliver(Abort(reason));
        app.Pump();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.Null(app.Official);
        Assert.Contains(explanation, app.Notice!.Title);
        Assert.True(app.Lobby.Loading);
        Assert.Equal(500, app.Lobby.Best!.Score);
        Assert.False(app.Play());
        Assert.Equal(reason, Assert.IsType<StopRoundMessage>(await server.NextSentAsync()).Reason);
        await AnswerBoardAsync(app, server);
        Assert.Null(app.Lobby.Best);
        Assert.True(app.Play());
        Assert.Null(app.Notice);
        Assert.False(app.Round.Interrupted);
        Assert.False(app.Round.Stopping);
    }

    [Theory]
    [InlineData(StopReason.FocusLoss, false)]
    [InlineData(StopReason.DisplayChange, false)]
    [InlineData(StopReason.Menu, false)]
    [InlineData(StopReason.FocusLoss, true)]
    public async Task Interruption_while_stopping_cancels_only_the_queued_restart(StopReason reason, bool completed)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Run(app, server);
        app.Interrupt(StopReason.Restart);
        app.Interrupt(reason);
        app.Interrupt(StopReason.Restart);
        Assert.True(app.Round.Stopping);
        Assert.False(app.Round.CanShoot);
        var stop = Assert.IsType<StopRoundMessage>(await server.NextSentAsync());
        Assert.Equal((0L, RankedStopReasons.Restart), (stop.RoundId, stop.Reason));

        server.Deliver(completed ? End() : Abort(RankedStopReasons.Restart));
        app.Pump();
        Assert.Equal(completed ? RankedView.Official : RankedView.Lobby, app.View);
        Assert.Equal(completed, app.Official is not null);
        await CheckOutboxAsync(server);
        Assert.Single(server.Sent.OfType<StopRoundMessage>());
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Fact]
    public async Task Busy_refuses_the_start_even_with_a_pending_restart()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        app.Interrupt(StopReason.Restart);
        server.Deliver(Error("busy"));
        app.Pump();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.Contains("busy", app.Notice!.Title);
        Assert.DoesNotContain(Raw, app.Notice.Detail);
        Assert.Null(app.Official);
        Assert.Equal(500, app.Lobby.Best!.Score);
        Assert.False(app.Round.Stopping);
        await AnswerBoardAsync(app, server);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
        Assert.True(app.Play());
    }

    [Fact]
    public async Task A_refused_start_then_shutdown_needs_reconnect_without_suggesting_a_pending_save()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        app.Interrupt(StopReason.Restart);
        server.Deliver(Error("busy"));
        server.Deliver(Error("serverShutdown"));
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.Equal("Ranked server is stopping.", app.Notice!.Title);
        Assert.True(app.Notice.Retry);
        Assert.Null(app.Official);
    }

    [Fact]
    public async Task Completion_beats_a_pending_restart_and_play_again_clears_metadata()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        server.Deliver(Starting());
        app.Pump();
        server.Deliver(End());
        app.Interrupt(StopReason.Restart);
        app.Pump();
        Assert.IsType<StopRoundMessage>(await server.NextSentAsync());
        await CheckOutboxAsync(server);
        Assert.Equal(RankedView.Official, app.View);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
        var official = app.Official!;
        Assert.Equal(new RankedSettlement(0, true, 12), official.Settlement);
        Assert.Equal((4300, 43, 7, 1, 2), (official.Result.Score, official.Result.Hits, official.Result.Misses,
            official.Result.Expired, official.Result.Rejected));
        Assert.Equal((8600, (int?)51, (long?)52_345), (official.Result.AccuracyBasisPoints,
            official.Result.MedianAcquisitionTicks, official.Result.MeanAcquisitionTicksX1000));
        Assert.True(app.Play());
        Assert.False(app.Play());
        Assert.Null(app.Official);
        Assert.Null(app.Round.Presented);
        Assert.IsType<StartRoundMessage>(await server.NextSentAsync());
        server.Deliver(Starting(1));
        server.Deliver(End());
        app.Pump();
        Assert.Null(app.Official);
        server.Deliver(End() with { RoundId = 1, NewBest = false, Rank = null });
        app.Pump();
        Assert.Equal(new RankedSettlement(1, false, null), app.Official!.Settlement);
    }

    [Fact]
    public async Task Leaderboard_from_official_always_reloads_top()
    {
        await using var app = NewApp();
        var server = await _environment.OpenLobbyAsync(app);
        await AnswerBoardAsync(app, server);
        app.Select("friends");
        await AnswerBoardAsync(app, server);
        Assert.True(app.Play());
        Assert.IsType<StartRoundMessage>(await server.NextSentAsync());
        server.Deliver(Starting());
        server.Deliver(End());
        app.Pump();
        app.ShowBoard();
        app.ShowBoard();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.True(app.Lobby.Loading);
        Assert.False(app.Play());
        Assert.Null(app.Official);
        Assert.Equal("top", (await AnswerBoardAsync(app, server, 4300)).Kind);
        Assert.Equal(4300, app.Lobby.Best!.Score);
        Assert.True(app.Lobby.CanPlay);
    }

    [Theory]
    [InlineData(StopReason.FocusLoss, StopReason.DisplayChange, "focusLoss")]
    [InlineData(StopReason.DisplayChange, StopReason.FocusLoss, "displayChange")]
    public async Task Finalization_retains_first_interruption(StopReason first, StopReason next, string reason)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        var round = app.Round;
        Assert.Equal(7200, round.Presented!.Tick);
        Assert.Empty(round.Presented.Targets);
        Assert.True(round.Waiting);
        Assert.False(round.CanShoot);
        Assert.Null(app.Official);

        app.Interrupt(StopReason.Restart);
        app.Interrupt(first);
        app.Pump();
        app.Interrupt(next);
        Assert.True(round.Waiting);
        Assert.True(round.Interrupted);
        Assert.False(round.Stopping);
        Assert.False(app.Play());
        await CheckOutboxAsync(server);
        _clock.NowMicroseconds += 9_000_000;
        Resume(app, server);
        Assert.False(round.Waiting);
        Assert.True(round.Stopping);
        Assert.True(round.Interrupted);
        Assert.False(round.CanShoot);
        Assert.Empty(round.Presented!.Targets);
        app.Interrupt(next);
        Assert.IsType<StopRoundMessage>(await server.NextSentAsync());
        await CheckOutboxAsync(server);
        Assert.Equal(reason, Assert.Single(server.Sent.OfType<StopRoundMessage>()).Reason);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());

        // The earlier finalization deadline no longer applies. The stop gets its own ten seconds.
        _clock.NowMicroseconds += 9_999_999;
        app.Pump();
        Assert.Equal(RankedView.Round, app.View);
        Assert.False(round.CanShoot);
        _clock.NowMicroseconds++;
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.True(app.Notice!.Retry);
        Assert.Null(app.Official);
        Assert.False(round.Interrupted);
    }

    [Fact]
    public async Task An_uninterrupted_resume_can_shoot_and_a_new_wait_gets_a_full_deadline()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        app.Interrupt(StopReason.Restart);
        _clock.NowMicroseconds += 9_000_000;
        Resume(app, server);
        Assert.False(app.Round.Waiting);
        Assert.True(app.Round.CanShoot);
        Assert.Equal(2, Assert.Single(app.Round.Presented!.Targets).Id);
        await CheckOutboxAsync(server);
        _clock.NowMicroseconds += 500_000;
        app.Pump();
        Assert.True(app.Round.Waiting);
        _clock.NowMicroseconds += 9_999_999;
        app.Pump();
        Assert.Equal(RankedView.Round, app.View);
        _clock.NowMicroseconds++;
        app.Pump();
        AssertUnconfirmed(app);
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Fact]
    public async Task Focus_loss_in_the_first_finalizing_snapshot_is_already_an_interruption()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        app.Round.Session.StateChanged += snapshot =>
        {
            if (snapshot.State == SessionStates.Finalizing) app.Interrupt(StopReason.FocusLoss);
        };
        Wait(app, server);
        Assert.True(app.Round.Interrupted);
        Resume(app, server);
        Assert.False(app.Round.CanShoot);
        Assert.Equal("focusLoss", Assert.IsType<StopRoundMessage>(await server.NextSentAsync()).Reason);
    }

    [Fact]
    public async Task A_nested_pump_cannot_apply_shutdown_between_the_terminal_snapshot_and_completion()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        var views = new List<RankedView>();
        app.Changed += () => views.Add(app.View);
        app.Round.Session.StateChanged += snapshot =>
        {
            if (snapshot.State == SessionStates.Completed) app.Pump();
        };
        server.Deliver(End());
        server.Deliver(Error("serverShutdown"));
        app.Pump();
        Assert.Equal([RankedView.Official], views);
        Assert.Equal(0L, app.Official!.Result.RoundId);
        Assert.True(app.RequiresReconnect);
    }

    [Fact]
    public async Task Pump_from_synchronous_stop_snapshot_cannot_lose_a_queued_completion_to_shutdown()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Run(app, server);
        var views = new List<RankedView>();
        app.Changed += () => views.Add(app.View);
        int removals = 0;
        app.Round.Session.StateChanged += snapshot =>
        {
            if (snapshot.State != SessionStates.Running || snapshot.Targets.Count != 0) return;
            removals++;
            app.Pump();
        };
        server.Deliver(End());
        server.Deliver(Error("serverShutdown"));
        app.Interrupt(StopReason.Restart);
        Assert.Equal(1, removals);
        app.Pump();
        Assert.Equal([RankedView.Official], views);
        Assert.Equal(new RankedSettlement(0, true, 12), app.Official!.Settlement);
        Assert.True(app.RequiresReconnect);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Received_terminal_precedes_timeout_or_close(bool received)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        var round = app.Round;
        app.Interrupt(StopReason.FocusLoss);
        var views = new List<RankedView>();
        app.Changed += () => views.Add(app.View);
        _clock.NowMicroseconds += 10_000_000;
        server.Deliver(Error("serverShutdown"));
        if (received) server.Deliver(End());
        server.Close(Raw);
        app.Pump();
        app.Pump();
        Assert.Single(views);
        Assert.False(round.Interrupted);
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
        if (received)
        {
            Assert.Equal(RankedView.Official, app.View);
            Assert.Equal(0L, app.Official!.Result.RoundId);
            Assert.Equal(new RankedSettlement(0, true, 12), app.Official.Settlement);
            Assert.Null(app.Notice);
            Assert.True(app.RequiresReconnect);
        }
        else
        {
            AssertUnconfirmed(app);
            Assert.Contains("Ranked server is stopping.", app.Notice!.Detail);
        }
    }

    [Theory]
    [InlineData("replaced", "Signed in elsewhere.")]
    [InlineData("authFailed", "Steam authentication is unavailable.")]
    [InlineData("serverShutdown", "Ranked server is stopping.")]
    public async Task Specific_close_during_play_and_wait_uses_safe_copy(string code, string explanation)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Run(app, server);
        var round = app.Round;
        server.Deliver(Error(code));
        server.Close(Raw);
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.Equal(explanation, app.Notice!.Title);
        Assert.Equal(RankedResultProblem.None, app.Notice.ResultProblem);
        Assert.True(app.Notice.Retry);
        Assert.DoesNotContain(Raw, app.Notice.Detail);
        Assert.False(round.CanShoot);
        Assert.Null(app.Official);

        server = await _environment.PlayAsync(app);
        Wait(app, server);
        server.Deliver(Error(code));
        app.Pump();
        AssertUnconfirmed(app);
        Assert.Contains(explanation, app.Notice!.Detail);
    }

    [Theory]
    [InlineData("saveFailed")]
    [InlineData("saveUnconfirmed")]
    [InlineData(null)]
    public async Task A_failed_or_unconfirmed_save_never_resubmits_or_infers_a_result(string? code)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        if (code is not null) server.Deliver(Error(code));
        server.Close(Raw);
        app.Pump();
        if (code == "saveFailed")
        {
            Assert.Equal(RankedView.Problem, app.View);
            Assert.Equal("Couldn’t save this round", app.Notice!.Title);
            Assert.Equal(RankedResultProblem.SaveFailed, app.Notice.ResultProblem);
            Assert.Equal("The server couldn’t save your result. This round won’t count toward your best.", app.Notice.Detail);
        }
        else
        {
            AssertUnconfirmed(app);
        }
        Assert.True(app.Notice!.Retry);
        Assert.False(app.Play());
        Assert.Null(app.Official);
        var next = await _environment.OpenLobbyAsync(app);
        Assert.True(server.Disposed);
        await AnswerBoardAsync(app, next, 4300);
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.Null(app.Official);
        Assert.Equal(4300, app.Lobby.Best!.Score);
        Assert.Empty(next.Sent.OfType<StartRoundMessage>());
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Theory]
    [InlineData("restart", true, "stopped")]
    [InlineData("focusLoss", true, "focus")]
    [InlineData("replaced", false, "Signed in elsewhere.")]
    [InlineData("steamInvalid", false, "Steam authentication is unavailable.")]
    [InlineData("serverShutdown", false, "Ranked server is stopping.")]
    public async Task A_confirmed_abort_on_a_retired_session_needs_sign_in_and_never_restarts(
        string reason, bool close, string explanation)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Run(app, server);
        app.Interrupt(StopReason.Restart);
        Assert.IsType<StopRoundMessage>(await server.NextSentAsync());
        server.Deliver(Abort(reason));
        if (close)
        {
            server.Deliver(Error("serverShutdown"));
            server.Close(Raw);
        }
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.Contains(explanation, app.Notice!.Title);
        Assert.True(app.Notice.Retry);
        Assert.Null(app.Official);
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Official_survives_a_later_close_until_the_next_online_action(bool playAgain)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        server.Deliver(Starting());
        server.Deliver(End());
        app.Pump();
        var official = app.Official;
        Assert.NotNull(official);
        Assert.False(app.RequiresReconnect);
        int changes = 0;
        app.Changed += () => changes++;
        server.Close(Raw);
        app.Pump();
        app.Pump();
        Assert.Equal(1, changes);
        Assert.True(app.RequiresReconnect);
        Assert.Same(official, app.Official);
        Assert.Equal(RankedView.Official, app.View);
        Assert.Equal(1, _environment.Transports);
        if (playAgain) Assert.False(app.Play());
        else app.ShowBoard();
        Assert.Equal(RankedView.SigningIn, app.View);
        Assert.Null(app.Official);
        var next = await _environment.NextHelloAsync();
        next.Deliver(Welcome);
        await PumpUntilAsync(app, RankedView.Lobby);
        Assert.Equal("top", (await AnswerBoardAsync(app, next)).Kind);
        Assert.False(app.RequiresReconnect);
        Assert.Empty(next.Sent.OfType<StartRoundMessage>());
    }

    [Fact]
    public async Task The_stop_deadline_begins_before_the_id_and_is_not_reset_by_other_stops()
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        _clock.NowMicroseconds = 12_000_000;
        app.Interrupt(StopReason.Restart);
        _clock.NowMicroseconds += 9_999_999;
        app.Interrupt(StopReason.Restart);
        app.Pump();
        Assert.Equal(RankedView.Round, app.View);
        _clock.NowMicroseconds++;
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.True(app.Notice!.Retry);
        Assert.Null(app.Official);
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
        Assert.Single(server.Sent.OfType<StartRoundMessage>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_explicit_exit_during_finalization_suppresses_even_a_queued_result(bool inCallback)
    {
        await using var app = NewApp();
        var server = await _environment.PlayAsync(app);
        Wait(app, server);
        server.Deliver(End());
        if (inCallback) app.Round.Session.Completed += _ => app.Leave();
        else app.Interrupt(StopReason.Menu);
        app.Pump();
        Assert.Equal(RankedView.Closed, app.View);
        Assert.Null(app.Official);
        Assert.Empty(server.Sent.OfType<StopRoundMessage>());
    }

    private RankedCoordinator NewApp() => _environment.CreateCoordinator(_clock);

    private static void AssertUnconfirmed(RankedCoordinator app)
    {
        Assert.Equal(RankedView.Problem, app.View);
        Assert.Equal("Result unconfirmed", app.Notice!.Title);
        Assert.Equal(RankedResultProblem.Unconfirmed, app.Notice.ResultProblem);
        Assert.StartsWith("Reconnect to check your best and rank.", app.Notice.Detail);
        Assert.DoesNotContain(Raw, app.Notice.Detail);
        Assert.True(app.Notice.Retry);
        Assert.Null(app.Official);
    }

    private static RoundStartingMessage Starting(long id = 0) => new()
    {
        RoundId = id, CountdownMs = 3000, RulesHash = RankedSessionDriver.RulesHash,
    };

    private static TargetSpawnedMessage Spawn() => new()
    {
        RoundId = 0, TargetId = 1, RoundTick = 7080, StartTick = 0,
        State = new ChaosStateDto { X = 25_600L << 8, Y = 150_000L << 8, Vx = 100_000, Vy = 100_000, Dx = 0, Dy = 0 },
    };

    private static RoundEndedMessage End() => RankedSessionDriver.Ended() with { RoundId = 0 };
    private static RoundEndedMessage Abort(string reason) => End() with
    {
        Terminal = "aborted", AbortReason = reason, NewBest = false, Rank = null,
    };

    private static ServerErrorMessage Error(string code) => new() { Code = code, Message = Raw };

    private void Run(RankedCoordinator app, FakeRankedTransport server)
    {
        server.Deliver(Starting(), _clock.NowMicroseconds);
        _clock.NowMicroseconds += 3_000_000;
        server.Deliver(Spawn(), _clock.NowMicroseconds);
        _clock.NowMicroseconds += 16_667;
        app.Pump();
        Assert.True(app.Round.CanShoot);
    }

    private void Wait(RankedCoordinator app, FakeRankedTransport server)
    {
        Run(app, server);
        _clock.NowMicroseconds += 1_000_000;
        app.Pump();
        Assert.True(app.Round.Waiting);
    }

    private void Resume(RankedCoordinator app, FakeRankedTransport server)
    {
        server.Deliver(Spawn() with { TargetId = 2, RoundTick = 7140 }, _clock.NowMicroseconds);
        _clock.NowMicroseconds += 16_667;
        app.Pump();
    }

    // A pong sent after the frame's commands proves that the asynchronous sender got that far.
    private static async Task CheckOutboxAsync(FakeRankedTransport server)
    {
        server.Deliver(new PingMessage { PingId = 123, RttMs = 20 });
        Assert.IsType<PongMessage>(await server.NextSentAsync());
    }
}
