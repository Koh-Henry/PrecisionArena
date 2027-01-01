using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

public partial class SmokeTest
{
    private IEnumerable<bool> RankedStartupFailures()
    {
        _scenario = nameof(RankedStartupFailures);
        var fake = new SmokeRankedEnvironment { MissingEndpoint = true };
        Launch(ranked: fake);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        var app = _main.Ranked;

        // In this isolated launch, advance the sole consumer before the deferred switch can run.
        // This forces the fast worker failure without relying on which thread wins a frame.
        _main.SetProcess(false);
        Click(Ui.Centre(RankedButton("Ranked")));
        Check(System.Threading.SpinWait.SpinUntil(() =>
        {
            app.Pump();
            return app.View == RankedView.Problem;
        }, 3000), "missing endpoint did not fail sign-in");
        Check(Router.Current is MainMenu, "sign-in route was not deferred");
        _main.SetProcess(true);
        foreach (bool step in WaitFor<RankedLobbyScreen>()) yield return step;
        Check(RankedText("Ranked server configuration is missing or invalid.") && fake.IdentityStarts == 0,
            "early failure stranded the menu or started Steam");

        fake.MissingEndpoint = false;
        fake.MissingLibrary = true;
        Click(Ui.Centre(RankedButton("Retry")));
        foreach (bool step in RankedWait(() => app.View == RankedView.Problem, "missing Steam library")) yield return step;
        Check(RankedText("Steam files are missing or incompatible.") && fake.Connections == 0, "incorrect Steam library failure");
        Click(Ui.Centre(RankedButton("Main menu")));
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        Click(Ui.Centre(RankedButton("Ranked")));
        Click(Ui.Centre(RankedButton("Start practice")));
        foreach (bool step in WaitFor<PracticeScreen>()) yield return step;
        Check(app.View == RankedView.Closed, "a queued ranked attempt survived entry to practice");
        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
    }

    private IEnumerable<bool> RankedRestartAndMenu()
    {
        _scenario = nameof(RankedRestartAndMenu);
        var fake = new SmokeRankedEnvironment();
        foreach (bool step in PrepareRankedArena(fake)) yield return step;
        var server = fake.Current!;
        server.Starting(1);
        server.Complete(1);
        foreach (bool step in Frames(3)) yield return step;
        Click(Ui.Centre(RankedButton("Play again")));
        Key(Godot.Key.R);
        Check(_main.Ranked.Round.Stopping, "Play again lost a same-frame restart");
        server.Starting(2);
        foreach (bool step in RankedWait(() => server.Stops.Length == 1, "Play again restart")) yield return step;
        Check(server.Stops.Single() is { RoundId: 2, Reason: RankedStopReasons.Restart }, "restart stopped the wrong round");
        server.Abort(2, RankedStopReasons.Restart);
        foreach (bool step in RankedWait(() => server.Starts == 3, "acknowledged restart")) yield return step;
        server.Starting(3);
        server.Complete(3);
        server.Drop();
        foreach (bool step in Frames(3)) yield return step;
        Check(RankedText("Ranked — official") && RankedButton("Reconnect").Visible, "same-frame close lost the official result");
        Click(Ui.Centre(RankedButton("Menu")));
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        Check(_main.Ranked.View == RankedView.Closed && fake.Connections == 1, "Menu reconnected after completion");
    }

#if TOOLS
    // Observe the coordinator itself only on frame-driven launches. RankedStartupFailures pumps manually.
    private static Action ObserveRankedPumps(RankedCoordinator app)
    {
        ulong? lastFrame = null;
        ulong? duplicate = null;
        void OnPump()
        {
            ulong frame = Engine.GetProcessFrames();
            if (lastFrame == frame) duplicate = frame;
            lastFrame = frame;
        }

        app.PumpEntered += OnPump;
        return () =>
        {
            app.PumpEntered -= OnPump;
            Check(lastFrame is not null, "the Ranked coordinator never pumped");
            Check(duplicate is null, $"Ranked pumped more than once in frame {duplicate}");
        };
    }
#endif

    private IEnumerable<bool> RankedEndToEnd(Action<string>? capture = null)
    {
        _scenario = nameof(RankedEndToEnd);
        var fake = new SmokeRankedEnvironment();
        Launch(ranked: fake);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        var services = _main.Services;
        var app = _main.Ranked;
        var custom = PracticeSettings.Defaults with { TargetRadius = 64, LifetimeTicks = 360, SaveReplays = true };
        Check(services.UpdateSettings(custom) is null, "could not enable custom practice");
        foreach (bool step in StartRound()) yield return step;
        long practiceId = Screen<PracticeScreen>().LastSnapshot!.RoundId;
        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;

        // Compare the in-memory history and every persisted byte, including a real saved replay and the history backup.
        string History() => Convert.ToBase64String(HistoryJson.Serialize(services.Recorder.History.Entries));
        string Files() => string.Join("\n", Directory.GetFiles(_dataDirectory, "*", SearchOption.AllDirectories)
            .Order().Select(path => path + ":" + Convert.ToBase64String(File.ReadAllBytes(path))));
        CompletedRound practice = services.LastRound ?? throw new SmokeFailure("missing completed practice round");
        Check(practice.Result.RoundId == practiceId && services.LastRecord is { Saved: true, Message: null } record && record.Summary.RoundId == practiceId &&
            services.Recorder.History.Entries.LastOrDefault() == record.Summary, $"practice round {practiceId} was not recorded");
        string replays = Path.Combine(_dataDirectory, ReplayArchive.DirectoryName);
        string[] saved = Directory.Exists(replays) ? Directory.GetFiles(replays, $"*-{practiceId}.json") : [];
        Check(saved.Length == 1 && File.ReadAllText(saved[0]) == Simulation.ReplaySerializer.Serialize(practice.Replay),
            $"missing or incorrect practice replay for {practiceId}");
        string historyBefore = History();
        string archiveBefore = Files();
        var menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.ModeButtons[(int)PracticeMode.Moving]));
        yield return true;
        Check(RankedText("Custom practice: radius 64, lifetime 3.00 s"), "missing custom practice note");
        Check(Controls(menu).OfType<Button>().Any(b => b.IsVisibleInTree() && b.Text == "Ranked"), "missing Ranked button");
        var ranked = RankedButton("Ranked");
        Check(menu.StartButton.Text == "Start practice" && ranked.GetGlobalRect().Position.X > menu.StartButton.GetGlobalRect().End.X &&
            Ui.Centre(menu.StartButton).Y == Ui.Centre(ranked).Y && ranked.GetThemeStylebox("normal") is StyleBoxFlat,
            "expected outlined Ranked beside Start practice");

#if TOOLS
        Action checkPumps = ObserveRankedPumps(app);
#endif
        Click(Ui.Centre(ranked));
        foreach (bool step in RankedWait(() => fake.Current?.Hello == true, "menu sign-in")) yield return step;
        Check(RankedText("Signing in…"), "menu did not open Ranked");
        var cancelled = fake.Current!;
        Click(Ui.Centre(RankedButton("Main menu")));
        cancelled.Welcome();
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        Click(Ui.Centre(RankedButton("Ranked")));
        foreach (bool step in RankedWait(() => fake.Connections == 2 && fake.Current!.Hello, "second sign-in")) yield return step;
        Check(fake.Cancellations == 1 && RankedText("Signing in…"), "cancelled attempt reached the new lobby");
        capture?.Invoke("ranked-signin");

        foreach (bool step in RankedOfficialRound(fake, capture)) yield return step;
        foreach (bool step in RankedPlayAgain(fake)) yield return step;
        foreach (bool step in RankedRecovery(fake, capture)) yield return step;

        foreach (bool step in RankedWait(() => fake.Cancellations == fake.Connections, "final ticket cancellation")) yield return step;
        Check(app.View == RankedView.Closed && services.RoundsEnded == 1, "ranked left a session or recorded practice");
        Check(fake.MaxLiveIdentities == 1, $"expected one live Ranked identity at a time, saw {fake.MaxLiveIdentities}");
#if TOOLS
        checkPumps();
#endif
        string historyAfter = History();
        Check(historyAfter == historyBefore, "ranked changed practice history");
        Check(Files() == archiveBefore, "ranked changed the practice archive");

        fake.MissingEndpoint = true;
        int attempts = fake.ConfigReads;
        foreach (bool step in StartRound()) yield return step;
        Check(fake.ConfigReads == attempts && Screen<PracticeScreen>().LastSnapshot?.Targets.Single().Radius == 64 * ArenaLayout.SubunitsPerUnit,
            "offline custom practice changed after Ranked");
        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
    }

    private IEnumerable<bool> RankedOfficialRound(SmokeRankedEnvironment fake, Action<string>? capture)
    {
        _scenario = nameof(RankedOfficialRound);
        var app = _main.Ranked;
        var server = fake.Current!;
        const string longName = "straylight across the midnight sky";
        string[] names = ["Nova", "glasswing", "Lyra", longName, "Solstice", "Rook", "Mica", "Longbow", "halcyon", "koi"];
        fake.Name = id => Task.FromResult(id == SmokeRankedEnvironment.Player ? "Aster" : id <= (ulong)names.Length ? names[id - 1] : null);
        fake.Friends = [2, 4, 7, 9, 10];
        server.Welcome(new BestEntryDto { Rank = 6, Score = 6800, Misses = 8 });
        server.Deliver(new PingMessage { PingId = 1, RttMs = 42 });
        foreach (bool step in RankedWait(() => server.Query?.Kind == "top", "initial board")) yield return step;
        var own = RankedEntry(SmokeRankedEnvironment.Player, 6, 6800) with { Misses = 8 };
        LeaderboardEntryDto[] top =
        [
            RankedEntry(1, 1, 8200), RankedEntry(2, 2, 7600) with { Misses = 6 }, RankedEntry(3, 3, 7300) with { Misses = 5 },
            RankedEntry(4, 4, 7200) with { Misses = 2 }, RankedEntry(5, 5, 6900) with { Misses = 7 }, own,
            RankedEntry(6, 7, 6800) with { Misses = 10 }, RankedEntry(7, 8, 6500) with { Misses = 4 }, RankedEntry(8, 9, 6300),
            .. Enumerable.Range(10, 91).Select(rank => RankedEntry(rank == 43 ? 9 : (ulong)(rank + 100), rank, 6200 - 100 * ((rank - 10) / 8))
                with { Misses = 8 + (rank - 10) % 8 }),
        ];
        server.Reply(top, own);
        foreach (bool step in RankedWait(() => RankedText("YOU") && RankedText(longName), "Top names")) yield return step;
        var lobby = Screen<RankedLobbyScreen>();
        CheckCentred("Ranked Top", lobby.Content);
        CheckOnScreen("Ranked Top", lobby);
        capture?.Invoke("ranked-top");
        var friends = RankedButton("Friends");
        friends.GrabFocus();
        UiKey(Godot.Key.Enter);
        foreach (bool step in RankedWait(() => server.Query?.Kind == "friends", "Friends board")) yield return step;
        server.Reply([top[1], top[3], top[7], top[42], RankedEntry(10, 1001, 4600)], own);
        foreach (bool step in RankedWait(() => RankedText("1001") && RankedText(longName), "Friends names")) yield return step;
        Check(friends.HasFocus() && Router.Current == lobby, "Friends lost keyboard focus");
        CheckOnScreen("Ranked Friends", lobby);
        capture?.Invoke("ranked-friends");

        Click(Ui.Centre(RankedButton("Play Ranked Chaos")));
        foreach (bool step in WaitFor<RankedRoundScreen>()) yield return step;
        Check(app.Round.Request is { RulesetId: "chaos_click_v1", CustomRules: null }, "custom practice changed Ranked");
        server.Starting(1);
        yield return true;
        var arena = Screen<RankedRoundScreen>();
        arena.Pointer.Place(new Vector2(760, 620));
        foreach (bool step in Frames(3)) yield return step;
        Check(arena.Hud.CountdownText == "3" && RankedText("Chaos · 42 ms"), "incorrect initial countdown");
        capture?.Invoke("ranked-countdown");
        _clock.Advance(3_000_000);
        server.Spawn(1, 31, 2938);
        server.Deliver(new ShotDecidedMessage
        {
            RoundId = 1, TargetId = 30, Sequence = 33, Status = RankedShotStatuses.Hit, Reason = null, Hits = 30, Misses = 4,
        });
        _clock.Advance(16_667);
        yield return true;
        arena.Pointer.Place(new Vector2(830, 620));
        foreach (bool step in Frames(3)) yield return step;
        Check(arena.Arena.Target.Visible && arena.Hud.ScoreText == "3,000", "missing ranked target or live stats");
        capture?.Invoke("ranked-round");
        _clock.Advance(35_520_000);
        foreach (bool step in Frames(3)) yield return step;
        Check(RankedText("Waiting for the official result") && !arena.Arena.Target.Visible, "expected finalization");
        capture?.Invoke("ranked-wait");

        server.Complete(1);
        foreach (bool step in Frames(3)) yield return step;
        Check(RankedText("Ranked — official") && RankedText("Round complete"), "missing official result");
        Check(RankedText("7,400") && RankedText("NEW PERSONAL BEST") && RankedText("Global rank #3"), "missing official standings");
        Check(RankedText("74") && RankedText("5") && RankedText("0") && RankedText("93.67%") && RankedText("575 ms") && RankedText("616 ms"),
            "wrong official statistics");
        CheckOnScreen("Official result", Router.Current!);
        CheckCentred("Official result", Screen<RankedResultScreen>().Score);
        capture?.Invoke("ranked-official");

        Click(Ui.Centre(RankedButton("Leaderboard")));
        foreach (bool step in RankedWait(() => server.Query is { Kind: "top", RequestId: 3 }, "updated Top")) yield return step;
        own = own with { Rank = 3, Score = 7400, Misses = 5 };
        server.Reply([top[0], top[1], own, .. top[2..5].Select(row => row with { Rank = row.Rank + 1 }), .. top[6..]], own);
        foreach (bool step in RankedWait(() => RankedText("YOU") && RankedText("#3"), "updated personal best")) yield return step;
        Check(RankedText("7,400") && app.Official is null, "board did not reload after official result");
    }

    private IEnumerable<bool> RankedPlayAgain(SmokeRankedEnvironment fake)
    {
        _scenario = nameof(RankedPlayAgain);
        var server = fake.Current!;
        var app = _main.Ranked;
        Click(Ui.Centre(RankedButton("Play Ranked Chaos")));
        foreach (bool step in WaitFor<RankedRoundScreen>()) yield return step;
        server.Starting(2);
        server.Complete(2, newBest: false);
        foreach (bool step in Frames(3)) yield return step;
        Check(RankedText("4,200") && RankedText("Global rank #3") && !RankedText("NEW PERSONAL BEST"),
            "lower score showed the prior result or a badge");

        Click(Ui.Centre(RankedButton("Play again")));
        CheckFullscreenSuppressed();
        foreach (bool step in WaitFor<RankedRoundScreen>()) yield return step;
        server.Starting(3);
        server.Complete(2);
        yield return true;
        Check(app.View == RankedView.Round && app.Official is null && !RankedText("Ranked — official"), "stale result after Play again");
        server.Complete(3, newBest: false, rank: null);
        foreach (bool step in Frames(3)) yield return step;
        Check(RankedText("Ranked — official") && !Labels(Router.Current!).Any(l => l.IsVisibleInTree() && l.Text.Contains("Global rank")),
            "invented a missing rank");

        // The result still owns the Godot controls until the deferred arena switch.
        Click(Ui.Centre(RankedButton("Play again")));
        Key(Godot.Key.Escape);
        Check(app.View == RankedView.Round && app.Round.Stopping, "Play again lost the same-frame Escape");
        server.Starting(4);
        foreach (bool step in RankedWait(() => server.Stops.Length == 1, "deferred stop")) yield return step;
        Check(server.Stops.Single() is { RoundId: 4, Reason: RankedStopReasons.Menu }, "wrong Play again stop");
        server.Complete(4);
        foreach (bool step in Frames(3)) yield return step;
        var official = Router.Current;
        server.Drop();
        foreach (bool step in Frames(3)) yield return step;
        Check(Router.Current == official && RankedText("7,400") && RankedText("Ranked — official") && fake.Connections == 2,
            "a close replaced the official result or started another connection");
        foreach (bool step in RankedReconnect(fake, "Reconnect")) yield return step;
    }

    private IEnumerable<bool> RankedReconnect(SmokeRankedEnvironment fake, string label)
    {
        int count = fake.Connections;
        Click(Ui.Centre(RankedButton(label)));
        foreach (bool step in RankedWait(() => fake.Connections == count + 1 && fake.Current!.Hello, label)) yield return step;
        Check(RankedText("Signing in…") && fake.Cancellations == count, "reconnect reused the retired sign-in");
        var server = fake.Current!;
        server.Welcome();
        foreach (bool step in RankedWait(() => server.Query?.Kind == "top", "reconnected Top")) yield return step;
        var own = RankedEntry(SmokeRankedEnvironment.Player, 1, 7400);
        server.Reply([own], own);
        foreach (bool step in RankedWait(() => RankedText("YOU"), "reconnected standings")) yield return step;
        Check(_main.Ranked.Official is null && server.Starts == 0 && RankedText("7,400"), "refresh inferred or resubmitted a result");
    }

    private IEnumerable<bool> RankedRecovery(SmokeRankedEnvironment fake, Action<string>? capture)
    {
        _scenario = nameof(RankedRecovery);
        foreach (string code in new[] { RankedErrorCodes.SaveFailed, RankedErrorCodes.SaveUnconfirmed, "timeout" })
        {
            var server = fake.Current!;
            Click(Ui.Centre(RankedButton("Play Ranked Chaos")));
            foreach (bool step in WaitFor<RankedRoundScreen>()) yield return step;
            server.Starting(1);
            server.Spawn(1, 1, 7080);
            _clock.Advance(1_016_667);
            yield return true;
            Check(_main.Ranked.Round.Waiting, "no finalization before " + code);
            if (code == "timeout") _clock.Advance(10_000_000);
            else server.Deliver(new ServerErrorMessage { Code = code, Message = "private server error" });
            foreach (bool step in Frames(3)) yield return step;

            bool failed = code == RankedErrorCodes.SaveFailed;
            Check(RankedText(failed ? "Couldn’t save this round" : "Result unconfirmed") &&
                RankedText(failed ? "The server couldn’t save your result. This round won’t count toward your best."
                    : "Reconnect to check your best and rank."), "wrong recovery message for " + code);
            Check(_main.Ranked.Official is null && !RankedText("Ranked — official") && !RankedText("private server error"),
                "unsafe result for " + code);
            var result = Screen<RankedResultScreen>();
            var (score, badge, rank) = (result.Score, result.Badge, result.Rank);
            Check(!score.Visible && !badge.Visible && !rank.Visible, "unconfirmed score shown");
            CheckCentred("Result recovery", LabelWithText(result, _main.Ranked.Notice!.Title)!);
            CheckOnScreen("Result recovery", Router.Current!);
            if (code == "timeout")
            {
                Click(Ui.Centre(RankedButton("Menu")));
                foreach (bool step in WaitFor<MainMenu>()) yield return step;
                yield break;
            }

            capture?.Invoke(failed ? "ranked-save-failed" : "ranked-unconfirmed");
            foreach (bool step in RankedReconnect(fake, failed ? "Back to Ranked" : "Reconnect")) yield return step;
        }
    }

    // Wait for the real coordinator worker without advancing the simulated query and round deadlines.
    private static IEnumerable<bool> RankedWait(Func<bool> ready, string what)
    {
        for (int i = 0; !ready(); i++)
        {
            Check(i < 1200, $"timed out waiting for {what}");
            yield return true;
        }

        yield return true; // let containers settle
    }

    private Button RankedButton(string text) => Controls(Router.Current!).OfType<Button>()
        .Single(b => b.IsVisibleInTree() && b.Text == text);

    private bool RankedText(string text) => Labels(Router.Current!).Any(l => l.IsVisibleInTree() && l.Text == text);

    // Built-in Godot UI actions are bound to logical key codes. Game actions use physical codes.
    private void UiKey(Key key)
    {
        GetViewport().PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false }, true);
    }

    private static LeaderboardEntryDto RankedEntry(ulong id, int rank, int score) => new()
    {
        SteamId = id, Rank = rank, Score = score, Misses = 3, AchievedUtc = "2026-01-02T03:04:05.678Z",
    };

    private IEnumerable<bool> RankedLobbyNavigation()
    {
        _scenario = nameof(RankedLobbyNavigation);
        var fake = new SmokeRankedEnvironment();
        Launch(ranked: fake);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        var app = _main.Ranked;
        Router.OpenRanked();
        Check(Router.Current is MainMenu, "ranked switch ran during input");
        foreach (bool step in RankedWait(() => fake.Current?.Hello == true, "first sign-in")) yield return step;
        Check(RankedText("Signing in…"), "missing sign-in state");
        var cancelled = fake.Current!;
        Click(Ui.Centre(RankedButton("Main menu")));
        cancelled.Welcome();
        Check(app.View == RankedView.Closed, "menu did not invalidate sign-in immediately");
        foreach (bool step in RankedWait(() => fake.Cancellations == 1, "ticket cancellation")) yield return step;
        _ = Screen<MainMenu>();

        var pin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.Connect = pin.Task;
        Router.OpenRanked();
        foreach (bool step in RankedWait(() => fake.Connections == 2, "second attempt")) yield return step;
        pin.SetException(new RankedPinMismatchException());
        foreach (bool step in RankedWait(() => app.View == RankedView.Problem, "rejected pin")) yield return step;
        Check(RankedText("The server key doesn’t match this build."), "missing pin warning");
        Check(!Controls(Router.Current!).OfType<Button>().Any(b => b.IsVisibleInTree() && b.Text == "Retry"), "pin bypass offered");
        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;

        fake.Connect = Task.CompletedTask;
        Router.OpenRanked();
        foreach (bool step in RankedWait(() => fake.Connections == 3 && fake.Current!.Hello, "third attempt")) yield return step;
        fake.Current!.Drop();
        foreach (bool step in RankedWait(() => app.View == RankedView.Problem, "failed connection")) yield return step;
        Check(RankedText("Couldn’t reach the ranked server.") && !Labels(Router.Current!).Any(l => l.Text.Contains("private")), "unsafe sign-in notice");
        Click(Ui.Centre(RankedButton("Retry")));
        foreach (bool step in RankedWait(() => fake.Connections == 4 && fake.Current!.Hello, "retry")) yield return step;
        Check(RankedText("Signing in…") && fake.Cancellations == 3, "retry did not replace the failed attempt");
        CheckOnScreen("Ranked sign-in", Router.Current!);
        foreach (bool step in RankedStandings(fake)) yield return step;
        Key(Godot.Key.Escape);
        var screen = Screen<RankedLobbyScreen>();
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        foreach (bool step in RankedWait(() => fake.Cancellations == 4, "last ticket cancellation")) yield return step;
        Check(!IsInstanceValid(screen) && app.View == RankedView.Closed, "Back kept the lobby alive");

        // A new attempt must not invoke an exited screen or install a stale view if cancelled before replacement.
        Router.OpenRanked();
        app.Leave();
        yield return true;
        _ = Screen<MainMenu>();
        var shutdown = _main.BeginRankedShutdown();
        foreach (bool step in RankedWait(() => shutdown.IsCompleted, "ranked shutdown")) yield return step;
        Check(shutdown.IsCompletedSuccessfully, "ranked shutdown failed");
    }

    private IEnumerable<bool> RankedStandings(SmokeRankedEnvironment fake)
    {
        _scenario = nameof(RankedStandings);
        var server = fake.Current!;
        var late = new TaskCompletionSource<string?>();
        string persona = "[b]Pilot[/b] " + new string('W', 60);
        fake.Name = id => id switch
        {
            SmokeRankedEnvironment.Player => Task.FromResult<string?>(persona + "\n"),
            1 => late.Task,
            _ => Task.FromResult<string?>($"Player {id}"),
        };
        server.Welcome(new BestEntryDto { Rank = 1001, Score = 6800, Misses = 3 });
        foreach (bool step in RankedWait(() => server.Query?.Kind == "top", "Top 100")) yield return step;
        var screen = Screen<RankedLobbyScreen>();
        var play = RankedButton("Play Ranked Chaos");
        var table = Controls(screen).OfType<StandingsTable>().Single();
        var scroll = Controls(table).OfType<ScrollContainer>().Single();
        var header = LabelWithText(table, "SCORE")!;
        var top = RankedButton("Top 100");
        var friends = RankedButton("Friends");
        var refresh = RankedButton("Refresh");
        Check(play.Disabled && top.ButtonPressed && RankedText("Loading Top 100…"), "incorrect initial loading state");
        Check(RankedText(persona) && RankedText("—") && RankedText("6,800") && RankedText("#1001"), "missing welcome summary");
        Check(play.GlobalPosition.X < table.GlobalPosition.X, "Play must be left of standings");
        Check(play.GetThemeStylebox("normal") is StyleBoxTexture && play.GetCombinedMinimumSize().X <= 520,
            "gradient Play action is missing or too wide");
        CheckCentred("Ranked lobby", screen.Content);
        Check(screen.Content.Size.X == 1600 && table.Size.X == 1032 && table.GlobalPosition.X == 728, "wrong ranked column widths");

        server.Reply([]);
        foreach (bool step in RankedWait(() => !play.Disabled, "empty standings")) yield return step;
        Check(RankedText("No ranked rounds yet") && RankedText("Complete a round to get ranked.") &&
            Labels(screen).Count(l => l.IsVisibleInTree() && l.Text == "—") == 3, "no-best placeholders missing");
        Click(Ui.Centre(refresh));
        foreach (bool step in RankedWait(() => server.Query?.RequestId == 2, "refresh")) yield return step;
        Check(play.Disabled && !RankedButton("Main menu").Disabled, "refresh did not gate Play only");
        var full = Enumerable.Range(1, 100).Select(n => RankedEntry((ulong)n, n, 10000 - 100 * n)).ToArray();
        var own = full[5] = RankedEntry(SmokeRankedEnvironment.Player, 6, 9400);
        server.Reply(full, own);
        foreach (bool step in RankedWait(() => RankedText("Player 100"), "all standings")) yield return step;
        Check(!play.Disabled && RankedText("100 players ranked") && RankedText("#6"), "full board did not settle");
        var ownMarker = LabelWithText(scroll, "YOU")!;
        Check(ownMarker.Text == "YOU", "missing own marker");
        Check(ownMarker.GetThemeColor("font_color") == NeonPalette.Cyan, "own marker is not cyan");
        var name = LabelWithText(scroll, persona)!;
        Check(name.TextOverrunBehavior == TextServer.OverrunBehavior.TrimEllipsis && name.GetLineCount() == 1 &&
            name.GetGlobalRect().End.X <= ownMarker.GlobalPosition.X, "literal long name overlapped YOU");
        var score = LabelWithText(scroll, "9,400")!;
        Check(score.HorizontalAlignment == HorizontalAlignment.Right && score.GetGlobalRect().End.X == header.GetGlobalRect().End.X,
            $"score column {score.GetGlobalRect()} is not right-aligned under header {header.GetGlobalRect()}");
        CheckOnScreen("Ranked standings", screen);
        Vector2 before = play.GlobalPosition, headerBefore = header.GlobalPosition, footerBefore = refresh.GlobalPosition;
        float rowBefore = ownMarker.GlobalPosition.Y;
        scroll.GrabFocus();
        UiKey(Godot.Key.Pagedown);
        server.Deliver(new PingMessage { PingId = 1, RttMs = 42 });
        yield return true;
        Check(RankedText("42 ms") && ownMarker.GlobalPosition.Y < rowBefore && refresh.GlobalPosition == footerBefore, "scroll or ping reset standings");
        Check(play.GlobalPosition == before && header.GlobalPosition == headerBefore, "fixed controls moved");

        Click(Ui.Centre(refresh));
        foreach (bool step in RankedWait(() => server.Query?.RequestId == 3, "pending refresh")) yield return step;
        fake.Friends = Enumerable.Range(1, 273).Select(n => (ulong)n).ToArray();
        top.GrabFocus();
        UiKey(Godot.Key.Tab);
        Check(friends.HasFocus() && friends.GetThemeStylebox("focus") is StyleBoxFlat { BorderWidthTop: > 0 } ring &&
            ring.BorderColor == NeonPalette.Magenta, "no visible Friends keyboard focus");
        UiKey(Godot.Key.Enter);
        Check(friends.ButtonPressed && RankedText("Loading Friends…") && play.Disabled && !RankedText("YOU"), "late selection did not change view");
        fake.Name = id => Task.FromResult<string?>(id == 1 ? "New name" : "Pilot");
        server.Reply(full, own);
        foreach (bool step in RankedWait(() => server.Query?.Kind == "friends", "Friends after Top")) yield return step;
        Check(!RankedText("YOU") && play.Disabled, "stale Top rows reached Friends");
        server.Reply([RankedEntry(1, 1001, 700)], own);
        late.SetResult("Stale name");
        foreach (bool step in RankedWait(() => !play.Disabled, "Friends standings")) yield return step;
        Check(RankedText("Showing 250 of 273 friends") && RankedText("1001") && RankedText("New name") && !RankedText("Stale name"),
            "wrong Friends filter, rank or name");
        CheckOnScreen("Ranked Friends", screen);
        Click(Ui.Centre(refresh));
        foreach (bool step in RankedWait(() => server.Query?.RequestId == 5, "Friends refresh")) yield return step;
        server.Deliver(new LeaderboardBusyMessage { RequestId = 5 });
        yield return true;
        Check(RankedText("Leaderboard busy. Try Refresh.") && RankedText("New name") && !play.Disabled, "busy lost the last board");
        fake.Friends = [];
        Click(Ui.Centre(refresh));
        foreach (bool step in RankedWait(() => server.Query?.RequestId == 6, "empty Friends")) yield return step;
        server.Reply([], own);
        yield return true;
        Check(RankedText("No friends have ranked yet") && !play.Disabled, "missing empty Friends state");
        fake.Friends = null;
        Click(Ui.Centre(refresh));
        yield return true;
        Check(RankedText("Steam friends unavailable") && !play.Disabled, "failed Steam lookup blocked Play");
        Click(Ui.Centre(top));
        Check(top.ButtonPressed && play.Disabled, "Top did not work after unavailable Steam friends");
        foreach (bool step in RankedWait(() => server.Query?.RequestId == 7, "return to Top")) yield return step;
        server.Reply(full, own);
        foreach (bool step in RankedWait(() => !play.Disabled, "Play after Top")) yield return step;

        // The coordinator enters Round immediately, while the lobby still receives this input batch.
        var app = _main.Ranked;
        long attempt = app.AttemptId;
        Click(Ui.Centre(play));
        Check(app.View == RankedView.Round && app.Round.Phase == SessionPhase.Preparing, "Play did not start preparing");
        Key(Godot.Key.Escape);
        Check(app.View == RankedView.Round && app.Round.Stopping && app.AttemptId == attempt && !app.RequiresReconnect,
            "Escape after Play discarded the preparing ranked session");
        yield return true;
        server.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "private refusal" });
        foreach (bool step in RankedWait(() => app.View == RankedView.Lobby && Router.Current is RankedLobbyScreen, "start refusal")) yield return step;
        Check(RankedText("The ranked server is busy.\nTry starting another round.") && app.AttemptId == attempt,
            "pending stop did not settle back in the same lobby");
    }

    private IEnumerable<bool> PrepareRankedArena(SmokeRankedEnvironment fake)
    {
        Launch(new LaunchOptions(DiagnosticsLevel.Samples, InputAccumulation.OffDuringRounds, false, []), ranked: fake);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        var app = _main.Ranked;
        Router.OpenRanked();
        foreach (bool step in RankedWait(() => fake.Current?.Hello == true, "arena sign-in")) yield return step;
        var server = fake.Current!;
        server.Welcome();
        foreach (bool step in RankedWait(() => server.Query is not null, "arena board")) yield return step;
        server.Reply([]);
        foreach (bool step in RankedWait(() => app.Lobby.CanPlay, "ready to play")) yield return step;
        Click(Ui.Centre(RankedButton("Play Ranked Chaos")));
        Check(app.View == RankedView.Round && Router.Current is RankedLobbyScreen, "expected deferred arena switch");
    }

    private IEnumerable<bool> RankedArenaLifecycle()
    {
        _scenario = nameof(RankedArenaLifecycle);
        bool saved = Input.UseAccumulatedInput;
        var fake = new SmokeRankedEnvironment();
        foreach (bool step in PrepareRankedArena(fake)) yield return step;
        var app = _main.Ranked;
        var server = fake.Current!;
        CheckFullscreenSuppressed();
        yield return true;
        Check(CountDescendants<ArenaView>(Router.Current!) == 1 && CountDescendants<SessionController>(Router.Current!) == 0,
            "expected one shared arena without a practice session controller");
        var screen = Screen<RankedRoundScreen>();
        var pointer = screen.Pointer;
        var router = screen.Router;
        var target = screen.Arena.Target;
        var hud = screen.Hud;
        var trigger = new Vector2(600, 700);
        Check(!pointer.Captured && !target.Visible, "preparation captured aim");
        server.Starting(1, 1500);
        yield return true;
        yield return true;
        Check(RankedText("RANKED") && RankedText("Chaos · —") && hud.CountdownText == "2", "missing ranked countdown or mode");
        CheckCentred("Ranked countdown", hud.CountdownLabel, 960, 540);
        CheckFullscreenSuppressed();
        Click(trigger);
        Check(router.Submitted == 0, "countdown accepted input");
        server.Deliver(new PingMessage { PingId = 1, RttMs = 42 });
        _clock.Advance(500_000);
        yield return true;
        Check(hud.CountdownText == "1" && RankedText("Chaos · 42 ms"), "countdown or ping stalled between snapshots");
        _clock.Advance(1_000_000);
        yield return true;
        Click(trigger);
        Check(hud.CountdownText == "" && !target.Visible && router.Submitted == 0, "countdown started play locally");
        server.Spawn(1, 1, 7080);
        yield return true;
        Click(trigger);
        Check(router.Submitted == 0 && !target.Visible, "render margin accepted a shot");
        _clock.Advance(16_667);
        yield return true;
        yield return true;
        Check(pointer.Captured && !Input.UseAccumulatedInput && target.Visible && target.Look.Id == "orange", "first target did not enable aim");
        Check(hud.Timer.Text == "1.00" && hud.Strip.Size.Y == ArenaLayout.HudHeight, "incorrect ranked timer or strip height");
        CheckCentred("Ranked timer", hud.Timer);
        CheckOnScreen("Ranked round", screen);
        CheckFullscreenSuppressed();
        pointer.Place(new Vector2(400, 50));
        Click(trigger);
        Check(router.Submitted == 0 && router.IgnoredOutsideArena == 1, "ranked shot crossed the HUD");
        pointer.Place(target.Position);
        Click(trigger);
        Check(router.Submitted == 1 && screen.Arena.Feedback.Count == 1, "ranked shot did not use shared feedback");
        foreach (bool step in RankedWait(() => server.Shots.Length == 1, "predicted shot")) yield return step;
        Check(!target.Visible && pointer.Captured && hud.ScoreText == "0" && server.Shots.Single().Sequence == 0,
            "predicted hit changed the score, failed to hide the target or released aim");
        Click(trigger);
        _clock.Advance(200_000);
        yield return true;
        Check(router.Submitted == 1 && hud.Timer.Text == "1.00", "hidden target accepted input or advanced time");
        server.Deliver(new ShotDecidedMessage
        {
            RoundId = 1, TargetId = 1, Sequence = 0, Status = RankedShotStatuses.Miss, Reason = null, Hits = 0, Misses = 1,
        });
        yield return true;
        Check(target.Visible && hud.Timer.Text == "0.80" && hud.ScoreText == "0" && RankedText("1"), "miss did not restore target and counters");
        pointer.Place(target.Position);
        Click(trigger);
        foreach (bool step in RankedWait(() => server.Shots.Length == 2, "second shot")) yield return step;
        server.Deliver(new ShotDecidedMessage
        {
            RoundId = 1, TargetId = 1, Sequence = 1, Status = RankedShotStatuses.Hit, Reason = null, Hits = 1, Misses = 1,
        });
        _clock.Advance(800_000);
        yield return true;
        yield return true;
        Check(!pointer.Captured && !target.Visible, "waiting captured aim");
        Check(Input.UseAccumulatedInput == saved, "input settings leaked");
        Check(app.Round.Waiting && RankedText("Waiting for the official result") && app.Official is null, "local timer fabricated a result");
        CheckFullscreenSuppressed();
        CheckOnScreen("Ranked waiting", screen);
        Key(Godot.Key.R);
        Click(trigger);
        Check(router.Submitted == 2 && !app.Round.Stopping, "waiting accepted restart or input");
        server.Spawn(1, 2, 7140);
        _clock.Advance(16_667);
        yield return true;
        Check(pointer.Captured && target.TargetId == 2 && !RankedText("Waiting for the official result"), "uninterrupted resume failed");
        Check(hud.Timer.Text == "0.50" && hud.ScoreText == "100" && RankedText("50.00%"), "server decision missing after resume");
        _clock.Advance(500_000);
        yield return true;
        _main.Notification((int)NotificationApplicationFocusOut);
        GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
        _main.Notification((int)NotificationApplicationFocusIn);
        Check(app.Round.Waiting && app.Round.Interrupted && !app.Round.Stopping, "focus loss abandoned the pending result");
        server.Spawn(1, 3, 7180);
        _clock.Advance(16_667);
        yield return true;
        Click(trigger);
        Check(!pointer.Captured && !target.Visible && router.Submitted == 2 && app.Round.Stopping, "interrupted resume allowed aim");
        CheckFullscreenSuppressed();
        server.Deliver(new PingMessage { PingId = 2, RttMs = 41 });
        foreach (bool step in RankedWait(() => server.LastPong == 2, "stop queue to drain")) yield return step;
        Check(server.Stops is [{ RoundId: 1, Reason: RankedStopReasons.FocusLoss }] && server.Starts == 1, "first interruption did not stop exactly once");
        server.Abort(1, RankedStopReasons.FocusLoss);
        foreach (bool step in WaitFor<RankedLobbyScreen>()) yield return step;
        Check(!IsInstanceValid(screen) && app.Official is null && !app.RequiresReconnect, "abort lost the session or showed a result");
        Check(_main.Services.RoundsEnded == 0 && _main.Services.LastDiagnosticsSave is null, "ranked round recorded locally");
        Check(_main.Services.Diagnostics is { RoundId: LocalPracticeSession.NoRound, Capturing: false, TapPresses: 0, RouterSubmitted: 0 },
            "ranked input reached practice diagnostics");

        foreach (bool step in RankedInterruptions(saved)) yield return step;
    }

    private void CheckFullscreenSuppressed()
    {
        bool before = _main.Services.Settings.Fullscreen;
        Key(Godot.Key.F11);
        Check(_main.Services.Settings.Fullscreen == before, "F11 changed the display during Ranked");
    }

    private IEnumerable<bool> RankedInterruptions(bool saved)
    {
        _scenario = nameof(RankedInterruptions);
        foreach (string first in new[] { RankedStopReasons.FocusLoss, RankedStopReasons.DisplayChange, RankedStopReasons.Restart })
        {
            var pending = new SmokeRankedEnvironment();
            foreach (bool step in PrepareRankedArena(pending)) yield return step;
            var transport = pending.Current!;
            if (first == RankedStopReasons.Restart) Key(Godot.Key.R);
            if (first == RankedStopReasons.DisplayChange) GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
            else _main.Notification((int)NotificationWMWindowFocusOut);
            Check(_main.Ranked.Round.Stopping, "deferred arena missed " + first);
            yield return true;
            var arena = Screen<RankedRoundScreen>();
            Check(!arena.Pointer.Captured && !arena.Pointer.Visible, "deferred arena captured after " + first);
            transport.Starting(1);
            transport.Spawn(1, 1, 0);
            _clock.Advance(16_667);
            foreach (bool step in RankedWait(() => transport.Stops.Length > 0, "pending " + first)) yield return step;
            Check(transport.Stops.Single().Reason == first && !arena.Pointer.Captured && !arena.Arena.Target.Visible,
                "pending interruption allowed a target or capture");
            transport.Abort(1, first);
            yield return true;
            Check(_main.Ranked.View == RankedView.Lobby && transport.Starts == 1, "interrupted restart reopened the arena");
        }

        var fake = new SmokeRankedEnvironment();
        foreach (bool step in PrepareRankedArena(fake)) yield return step;
        var app = _main.Ranked;
        var server = fake.Current!;
        yield return true;
        var screen = Screen<RankedRoundScreen>();
        var pointer = screen.Pointer;
        server.Starting(2);
        server.Spawn(2, 1, 0);
        _clock.Advance(16_667);
        yield return true;
        Key(Godot.Key.R);
        Key(Godot.Key.R);
        Check(!pointer.Captured && Input.UseAccumulatedInput == saved && app.Round.Stopping, "restart kept captured input");
        foreach (bool step in RankedWait(() => server.Stops.Length > 0, "restart stop")) yield return step;
        Check(server.Starts == 1 && server.Stops.Single().Reason == RankedStopReasons.Restart, "restart raced settlement");
        server.Abort(2, RankedStopReasons.Restart);
        foreach (bool step in RankedWait(() => server.Starts == 2, "restart start")) yield return step;
        Check(!pointer.Captured && !screen.Arena.Target.Visible, "restart recaptured while preparing");
        server.Starting(3);
        server.Spawn(3, 1, 0);
        _clock.Advance(16_667);
        yield return true;
        Check(pointer.Captured && !Input.UseAccumulatedInput, "restart did not re-enable aiming");
        Key(Godot.Key.Escape);
        Check(!pointer.Captured && Input.UseAccumulatedInput == saved && app.Round.Stopping, "Escape did not release immediately");
        foreach (bool step in RankedWait(() => server.Stops.Length == 2, "Escape stop")) yield return step;
        Check(server.Stops.Last() is { RoundId: 3, Reason: RankedStopReasons.Menu }, "Escape stop did not match the new round");
        server.Abort(3, RankedStopReasons.Menu);
        foreach (bool step in WaitFor<RankedLobbyScreen>()) yield return step;

        foreach (string exit in new[] { "menu", "focus", "resize", "disconnect" })
        {
            fake = new SmokeRankedEnvironment();
            foreach (bool step in PrepareRankedArena(fake)) yield return step;
            server = fake.Current!;
            yield return true;
            screen = Screen<RankedRoundScreen>();
            pointer = screen.Pointer;
            bool released = false;
            pointer.TreeExited += () => released = !pointer.Captured;
            server.Starting(1);
            server.Spawn(1, 1, 7080);
            _clock.Advance(16_667);
            yield return true;
            Check(pointer.Captured, "round never captured aim");
            if (exit == "disconnect")
            {
                server.Drop();
                yield return true;
                Check(_main.Ranked.View == RankedView.Problem && _main.Ranked.Official is null, "disconnect fabricated a result");
            }
            else if (exit == "menu")
            {
                _clock.Advance(1_000_000);
                yield return true;
                yield return true;
                Click(Ui.Centre(RankedButton("Menu")));
                foreach (bool step in WaitFor<MainMenu>()) yield return step;
                Check(_main.Ranked.View == RankedView.Closed && _main.Ranked.Official is null, "Menu left a pending result");
            }
            else
            {
                if (exit == "focus") _main.Notification((int)NotificationApplicationFocusOut);
                else GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
                Check(!pointer.Captured && !screen.Arena.Target.Visible && Input.UseAccumulatedInput == saved,
                    exit + " did not release aim immediately");
                foreach (bool step in RankedWait(() => server.Stops.Length > 0, exit + " stop")) yield return step;
                string reason = exit == "focus" ? RankedStopReasons.FocusLoss : RankedStopReasons.DisplayChange;
                Check(server.Stops.Single().Reason == reason, exit + " sent the wrong stop");
                server.Abort(1, reason);
                foreach (bool step in WaitFor<RankedLobbyScreen>()) yield return step;
            }

            Check(released && Input.UseAccumulatedInput == saved, exit + " leaked input");
        }
    }

    private IEnumerable<bool> PracticeLaunchNeverStartsRanked()
    {
        _scenario = nameof(PracticeLaunchNeverStartsRanked);
        var fake = new SmokeRankedEnvironment();
        Launch(ranked: fake);
#if TOOLS
        Action checkPumps = ObserveRankedPumps(_main.Ranked);
#endif
        foreach (bool step in StartRound())
        {
            yield return step;
        }

        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>())
        {
            yield return step;
        }

        Click(Ui.Centre(Screen<MainMenu>().HistoryButton));
        foreach (bool step in WaitFor<HistoryScreen>())
        {
            yield return step;
        }

        yield return true;
        Check(_main.Ranked.AttemptId == 0, "practice opened Ranked");
#if TOOLS
        checkPumps();
#endif
        var shutdown = _main.BeginRankedShutdown();
        Check(shutdown.IsCompletedSuccessfully && ReferenceEquals(shutdown, _main.BeginRankedShutdown()), "idle shutdown was incomplete or repeated");
        Launch();
        yield return true;
        Check(fake.ConfigReads == 0 && fake.IdentityStarts == 0 && fake.Connections == 0, "practice initialized Ranked");
    }
}
