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

/// <summary>
/// Development-only headless harness. Runs Main with a manual clock and injected input, one scripted step per frame
/// (an iterator yields once per frame), and exits 0 with "SMOKE PASS" or 1 with "SMOKE FAIL &lt;scenario&gt;: &lt;reason&gt;".
/// Its _Process runs before every other node, so clock changes and pushed input land before the session pumps.
/// </summary>
public partial class SmokeTest : Node
{
    private const int MaxFrames = 40_000;
    private const long FrameStepUs = 200_000;
    private const string CaptureArgument = "--ui-capture=";
    private readonly ManualSessionClock _clock = new();
    private readonly FixedSessionEntropy _entropy = new();
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "precision-arena-smoke-" + Guid.NewGuid().ToString("N"));
    private IEnumerator<bool>? _script;
    private Main _main = null!;
    private string _scenario = "setup";
    private int _frames;
    private string? _captureDirectory;

    private SceneRouter Router => _main.Router;

    public override void _Ready()
    {
        ProcessPriority = -100;
        _captureDirectory = OS.GetCmdlineUserArgs()
            .Where(a => a.StartsWith(CaptureArgument, StringComparison.Ordinal))
            .Select(a => a[CaptureArgument.Length..])
            .FirstOrDefault();
        Launch();
        _script = RunAndClose(_captureDirectory is null ? Script() : CaptureScript(_captureDirectory)).GetEnumerator();
    }

    public override void _ExitTree()
    {
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    /// <summary>A fresh Main on the same clock, entropy and data directory, like relaunching the game.</summary>
    private void Launch(LaunchOptions? options = null, IProtectionSession? protection = null, IRankedEnvironment? ranked = null)
    {
        if (_main is not null)
        {
            RemoveChild(_main);
            _main.QueueFree();
        }

        _main = GD.Load<PackedScene>("res://app/main.tscn").Instantiate<Main>();
        _main.ClockOverride = _clock;
        _main.EntropyOverride = _entropy;
        _main.DataDirectoryOverride = _dataDirectory;
        _main.LaunchOptionsOverride = options ?? LaunchOptions.Default;
        _main.ProtectionOverride = protection;
        _main.RankedEnvironmentOverride = ranked;
        AddChild(_main);
    }

    public override void _Process(double delta)
    {
        if (_script is null)
        {
            return;
        }

        try
        {
            if (++_frames > MaxFrames)
            {
                throw new SmokeFailure("watchdog: frame limit reached");
            }

            if (!_script.MoveNext())
            {
                _script = null;
                GD.Print(_captureDirectory is null ? "SMOKE PASS" : "UI CAPTURE PASS");
                GetTree().Quit(0);
            }
        }
        catch (Exception ex)
        {
            _script = null;
            GD.PrintErr($"SMOKE FAIL {_scenario}: {(ex is SmokeFailure ? ex.Message : ex.ToString())}");
            GetTree().Quit(1);
        }
    }

    private IEnumerable<bool> RunAndClose(IEnumerable<bool> steps)
    {
        foreach (bool step in steps)
        {
            yield return step;
        }

        _scenario = "application shutdown";
        var close = _main.CloseForExitAsync();
        while (!close.IsCompleted)
        {
            yield return true;
        }
        Check(close.GetAwaiter().GetResult() && !IsInstanceValid(_main), "the game scene is still live at engine shutdown");

        // The harness discarded many complete scenes. Exercise their managed finalizers
        // while the native engine can still service deferred releases on the main thread.
        var finalized = Task.Run(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        });
        while (!finalized.IsCompleted)
        {
            yield return true;
        }
        finalized.GetAwaiter().GetResult();

        // Headless frames can outrun the mixer. Let the final practice tone fade and
        // the next frame retire its playback. A suspended driver must not stall exit.
        var stopped = System.Diagnostics.Stopwatch.StartNew();
        while (stopped.ElapsedMilliseconds < 100 && AudioServer.GetTimeSinceLastMix() >= stopped.Elapsed.TotalSeconds)
        {
            yield return true;
        }
        yield return true;
    }

    private IEnumerable<bool> Script()
    {
        foreach (bool step in Scenarios())
        {
            yield return step;
        }

        // S9 may end Scenarios() early on a headless build that ignores window size; these always run.
        foreach (bool step in DiagnosticsReport())
        {
            yield return step;
        }

        foreach (bool step in ProtectionLifecycle())
        {
            yield return step;
        }

        foreach (bool step in AccumulationRestore())
        {
            yield return step;
        }

        foreach (bool step in NewModes())
        {
            yield return step;
        }

        foreach (bool step in CursorLookDrawing())
        {
            yield return step;
        }

        foreach (bool step in CustomCursorImport())
        {
            yield return step;
        }

        foreach (bool step in SettingsScreenScenario())
        {
            yield return step;
        }

        foreach (bool step in PracticePointerScenario())
        {
            yield return step;
        }

        foreach (bool step in NeonThemeScenario())
        {
            yield return step;
        }

        foreach (bool step in HistoryLayoutScenario())
        {
            yield return step;
        }

        foreach (bool step in CentringSweep())
        {
            yield return step;
        }

        foreach (bool step in PracticeLaunchNeverStartsRanked())
        {
            yield return step;
        }

        foreach (bool step in RankedArenaLifecycle())
        {
            yield return step;
        }

        foreach (bool step in RankedLobbyNavigation())
        {
            yield return step;
        }

        foreach (bool step in RankedStartupFailures())
        {
            yield return step;
        }

        foreach (bool step in RankedRestartAndMenu())
        {
            yield return step;
        }

        foreach (bool step in RankedEndToEnd())
        {
            yield return step;
        }
    }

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
        Key(Godot.Key.Escape);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;

        // Compare the in-memory history and every persisted byte, including a real saved replay and the history backup.
        string History() => Convert.ToBase64String(HistoryJson.Serialize(services.Recorder.History.Entries));
        string Files() => string.Join("\n", Directory.GetFiles(_dataDirectory, "*", SearchOption.AllDirectories)
            .Order().Select(path => path + ":" + Convert.ToBase64String(File.ReadAllBytes(path))));
        Check(Directory.GetFiles(Path.Combine(_dataDirectory, ReplayArchive.DirectoryName)).Length > 0, "missing practice replay");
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
#if DEBUG
        int framePumpCount = _main.MaxRankedPumpsPerFrame;
        Check(fake.MaxLiveIdentities == 1 && framePumpCount == 1, "duplicate ranked lifetime");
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
#if DEBUG
        Check(_main.MaxRankedPumpsPerFrame == 1, "expected a single Ranked pump per frame");
#endif
        var shutdown = _main.BeginRankedShutdown();
        Check(shutdown.IsCompletedSuccessfully && ReferenceEquals(shutdown, _main.BeginRankedShutdown()), "idle shutdown was incomplete or repeated");
        Launch();
        yield return true;
        Check(fake.ConfigReads == 0 && fake.IdentityStarts == 0 && fake.Connections == 0, "practice initialized Ranked");
    }

    /// <summary>S21: on each of the six screens the content is centred on x = 960 (the timer on 960, the countdown on (960, 540), the Settings seam on 960), every visible control lies inside 0-1920 x 0-1080, and the Settings option buttons fit their longest item.</summary>
    private IEnumerable<bool> CentringSweep()
    {
        _scenario = "S21";
        foreach (bool s in ScreenTour(CheckScreen))
        {
            yield return s;
        }
    }

    private void CheckScreen(string name)
    {
        switch (name)
        {
            case "menu":
                MainMenu menu = Screen<MainMenu>();
                CheckCentred("Menu", menu.Content);
                CheckOnScreen("Menu", menu);
                break;
            case "countdown":
                PracticeScreen countdown = Screen<PracticeScreen>();
                CheckCentred("Countdown", countdown.Hud.CountdownLabel, 960f, 540f);
                CheckOnScreen("Countdown", countdown);
                break;
            case "round":
                PracticeScreen round = Screen<PracticeScreen>();
                CheckCentred("Round", round.Hud.Timer);
                CheckOnScreen("Round", round);
                break;
            case "results":
                ResultsScreen results = Screen<ResultsScreen>();
                CheckCentred("Results", results.Panel);
                CheckOnScreen("Results", results);
                break;
            case "settings":
                SettingsScreen settings = Screen<SettingsScreen>();
                CheckSettingsLayout(settings);
                CheckOptionItemsFit("Settings", settings.Mode);
                CheckOptionItemsFit("Settings", settings.CursorLook);
                break;
            default:
                HistoryScreen history = Screen<HistoryScreen>();
                CheckCentred("History", history.Column);
                CheckOnScreen("History", history);
                break;
        }
    }

    /// <summary>Capture mode (--ui-capture=dir): render both practice and offline ranked tours in a real window.</summary>
    private IEnumerable<bool> CaptureScript(string directory)
    {
        _scenario = "capture";
        Directory.CreateDirectory(directory);
        void Save(string name)
        {
            using Image image = GetViewport().GetTexture().GetImage();
            Error saved = image.SavePng(Path.Combine(directory, name + ".png"));
            Check(saved == Error.Ok, $"could not save {name}.png ({saved})");
        }

        foreach (bool step in ScreenTour(Save)) yield return step;
        foreach (bool step in RankedEndToEnd(Save)) yield return step;
        // Release the windowed harness's hardware cursor while the renderer can still free its texture.
        Input.SetCustomMouseCursor(null);
        yield return true;
    }

    /// <summary>Visits menu, countdown, a running round (with a target), results, settings and a full History, in that order, and calls visit(name) three frames after each appears.</summary>
    private IEnumerable<bool> ScreenTour(Action<string> visit)
    {
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        if (_main.Services.Recorder.History.Entries.Count == 0)
        {
            SeedFullHistory();
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("menu");

        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        Router.ShowPractice(request);
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        // Keep the captured cursor off the countdown digit regardless of the initial desktop position.
        practice.Pointer.Place(new Vector2(760, 620));
        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        Check(practice.LastSnapshot?.State == SessionStates.Countdown, "the tour's practice screen is not counting down");
        visit("countdown");

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running && practice.LastSnapshot.Tick > 120 && practice.LastSnapshot.Targets.Count == 1, "a running round with a target"))
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("round");

        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        var result = new SessionResultDto
        {
            RoundId = 3,
            Origin = "local",
            Terminal = SessionStates.Completed,
            AbortReason = null,
            RulesHash = string.Empty,
            RulesetVersion = 1,
            SimulationVersion = 1,
            ProtocolVersion = 1,
            Hits = 24,
            Misses = 3,
            Expired = 33,
            Rejected = 0,
            Score = 2400,
            AccuracyBasisPoints = 8889,
            MedianAcquisitionTicks = 25,
            MeanAcquisitionTicksX1000 = 27_500,
        };
        var summary = new PracticeSummary(3, "2026-11-23T00:00:00Z", "local", PracticeSummary.Completed, null, null, "custom", "Moving", string.Empty, 1, 1, "mouse", 64, 360, 24, 3, 33, 0, 2400, 8889, 25, 27_500);
        Router.ShowResults(new ResultsModel(result, request, rules, new RecordOutcome(true, null, true, null, summary)));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("results");

        Router.ShowSettings();
        foreach (bool s in WaitFor<SettingsScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("settings");

        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        foreach (bool s in Frames(3))
        {
            yield return s;
        }

        visit("history");
    }

    private static IEnumerable<bool> Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return true;
        }
    }

    /// <summary>S20: a full History (40 entries, 12 personal bests including custom configurations) is centred, wraps its cards, scrolls its table and keeps Back on screen; aborted rows use the AbortedText look and the filter narrows the table.</summary>
    private IEnumerable<bool> HistoryLayoutScenario()
    {
        _scenario = "S20";
        File.Delete(_main.Services.HistoryStore.MainPath);
        File.Delete(_main.Services.HistoryStore.BackupPath);
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        PracticeHistory history = SeedFullHistory();
        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        HistoryScreen screen = Screen<HistoryScreen>();
        Check(screen.RowCount == 40, $"the full history lists {screen.RowCount} rows, not 40");
        Check(screen.BestCards.GetChildCount() == 12, $"the full history shows {screen.BestCards.GetChildCount()} cards, not 12");
        CheckCentred("History", screen.Column);
        Check(screen.Column.GetGlobalRect().Size.X <= 1380.5f, $"the history column is {screen.Column.GetGlobalRect().Size.X} wide");
        CheckOnScreen("History", screen);
        Rect2 back = screen.BackButton.GetGlobalRect();
        ScrollContainer? scroll = Controls(screen).OfType<ScrollContainer>().SingleOrDefault(c => c != screen.BestScroll);
        Check(scroll is not null, "the history table has no ScrollContainer");
        Rect2 table = scroll!.GetGlobalRect();
        Check(table.End.Y <= back.Position.Y + 0.5f, "the table scroller overlaps Back");
        Check(Labels(screen).Count(l => l.ThemeTypeVariation == NeonTheme.AbortedText) == 5, "the aborted rows do not use AbortedText");
        CheckHistoryColumnsAligned(screen, scroll, "a scrolling table");
        Label abortedLabel = Labels(screen).First(l => l.ThemeTypeVariation == NeonTheme.AbortedText);
        Check(abortedLabel.Text == "Aborted: focus lost" && abortedLabel.GetThemeColor("font_color") == NeonPalette.Miss, "an aborted row is not worded or coloured as a miss");
        Check(Labels(screen).All(l => !l.HasThemeFontSizeOverride("font_size") && !l.HasThemeColorOverride("font_color")), "a history label carries a raw style override");

        screen.Filter.Select(4);
        screen.Filter.EmitSignal(OptionButton.SignalName.ItemSelected, 4);
        int chaos = history.Entries.Count(e => e.Mode == PracticeSummary.ChaosMode);
        Check(screen.RowCount == chaos && screen.RowCount < 40, $"the chaos filter lists {screen.RowCount}, expected {chaos}");
        Check(screen.BestCards.GetChildCount() == history.Bests().Count(b => b.Mode == PracticeSummary.ChaosMode), "the chaos filter leaves the wrong cards");
        yield return true;
        yield return true;
        Check(screen.RowCount <= 10, $"the chaos filter still lists {screen.RowCount} rows, too many to be a short table");
        CheckHistoryColumnsAligned(screen, scroll, "a short table");

        // 30 personal bests: the cards scroll in a capped box, so the column still fits and Back stays on screen.
        AddMoreBests(history, 12, 30);
        Router.ShowMenu();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Router.ShowHistory();
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        HistoryScreen many = Screen<HistoryScreen>();
        Check(many.BestCards.GetChildCount() == 30, $"the history shows {many.BestCards.GetChildCount()} cards, not 30");
        CheckCentred("History (30 bests)", many.Column);
        CheckOnScreen("History (30 bests)", many);
        Rect2 manyBack = many.BackButton.GetGlobalRect();
        Check(manyBack.Position.Y >= 0f && manyBack.End.Y <= 1080f, $"with 30 personal bests Back is at {manyBack}, off the 1080 high screen");
        ScrollContainer? cardScroll = many.BestScroll;
        Check(cardScroll is not null, "the personal-best cards are not inside a ScrollContainer");
        Rect2 cardBox = cardScroll!.GetGlobalRect();
        Check(cardBox.Position.Y >= 0f && cardBox.End.Y <= 1080f && cardBox.Size.Y <= 280f, $"the cards' scroller is {cardBox}, not a capped box on screen");
        CheckCentred("History (card scroller)", cardScroll);
    }

    /// <summary>Adds one entry for each configuration from <paramref name="first"/> up to (not including) <paramref name="last"/>, so the history holds that many personal bests.</summary>
    private void AddMoreBests(PracticeHistory history, int first, int last)
    {
        for (int i = first; i < last; i++)
        {
            history.Add(new PracticeSummary(
                2000 + i,
                new DateTimeOffset(2026, 11, 21, 9, 0, 0, TimeSpan.Zero).AddMinutes(i).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                "LocalPractice",
                PracticeSummary.Completed,
                null,
                null,
                PayloadLimits.CustomPracticeRulesetId,
                PracticeSummary.StaticMode,
                "custom-" + i,
                1,
                1,
                "mouse",
                20 + i,
                60 + (20 * i),
                10 + i,
                1,
                0,
                0,
                (10 + i) * 100,
                8000,
                null,
                null));
        }

        Check(history.Bests().Count == last, $"the history has {history.Bests().Count} bests, expected {last}");
    }

    /// <summary>Fills the empty history with 40 entries (12 personal bests across custom configurations, some aborted) and saves it.</summary>
    private PracticeHistory SeedFullHistory()
    {
        PracticeHistory history = _main.Services.Recorder.History;
        Check(history.Entries.Count == 0, $"the seeded history started with {history.Entries.Count} entries");
        string[] modes = { PracticeSummary.StaticMode, PracticeSummary.MovingMode, PracticeSummary.MovingAnyMode, PracticeSummary.ChaosMode };
        for (int i = 0; i < 40; i++)
        {
            string mode = modes[i % modes.Length];
            bool aborted = i >= 12 && i % 5 == 0;
            string rulesHash = "custom-" + (i % 12);
            history.Add(new PracticeSummary(
                1000 + i,
                new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero).AddMinutes(i).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                "LocalPractice",
                aborted ? PracticeSummary.Aborted : PracticeSummary.Completed,
                aborted ? "focusLoss" : null,
                null,
                PayloadLimits.CustomPracticeRulesetId,
                mode,
                rulesHash,
                1,
                1,
                "mouse",
                20 + (3 * (i % 12)),
                60 + (20 * (i % 12)),
                10 + i,
                i % 7,
                0,
                0,
                (10 + i) * 100,
                8000,
                null,
                null));
        }

        Check(_main.Services.HistoryStore.Save(history).Saved, "could not save the seeded history");
        Check(history.Bests().Count == 12, $"the seeded history has {history.Bests().Count} bests, expected 12");

        return history;
    }

    /// <summary>Every header caption is centred over the matching cell of the first row, whether or not the rows scroll.</summary>
    private void CheckHistoryColumnsAligned(HistoryScreen screen, ScrollContainer scroll, string what)
    {
        Label[] headings = Labels(screen).Where(l => l.ThemeTypeVariation == NeonTheme.TableHeaderLabel).ToArray();
        Label[] cells = Labels(scroll).Take(6).ToArray();
        Check(headings.Length == 6 && cells.Length == 6, $"{what}: found {headings.Length} headings and {cells.Length} first-row cells");
        for (int i = 0; i < 6; i++)
        {
            float shift = headings[i].GetGlobalRect().GetCenter().X - cells[i].GetGlobalRect().GetCenter().X;
            Check(Mathf.Abs(shift) <= 1f, $"{what}: heading '{headings[i].Text}' is {shift} off its column");
        }
    }

    private IEnumerable<bool> OpenSettings()
    {
        Router.ShowSettings();
        foreach (bool s in WaitFor<SettingsScreen>())
        {
            yield return s;
        }
    }

    private static IEnumerable<Label> Labels(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Label label)
            {
                yield return label;
            }

            foreach (Label nested in Labels(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>Settings layout: the label/control seam and the form sit on x = 960, nothing visible leaves 0-1080 vertically, and the section headings read in order.</summary>
    private void CheckSettingsLayout(SettingsScreen settings)
    {
        Check(Mathf.Abs(settings.Seam - 960f) <= 1f, $"Settings: the seam is at x = {settings.Seam}, not 960");
        CheckCentred("Settings", settings.Form);
        CheckOnScreen("Settings", settings);

        string[] headings = Labels(settings).Where(l => l.ThemeTypeVariation == NeonTheme.SectionLabel).Select(l => l.Text).ToArray();
        Check(headings.SequenceEqual(new[] { "PRACTICE", "MOUSE & CURSOR", "DISPLAY & SOUND", "DATA" }), $"settings headings are [{string.Join(", ", headings)}]");
        Check(Labels(settings).All(l => !l.HasThemeFontSizeOverride("font_size") && !l.HasThemeColorOverride("font_color")), "a settings label carries a raw style override");
    }

    /// <summary>The control's centre X (and Y when given) is on the target within 1 logical unit; the failure names the screen, the control path and its rect.</summary>
    private static void CheckCentred(string screen, Control control, float x = 960f, float? y = null)
    {
        Vector2 centre = control.GetGlobalRect().GetCenter();
        Check(Mathf.Abs(centre.X - x) <= 1f && (y is null || Mathf.Abs(centre.Y - y.Value) <= 1f),
            $"{screen}: {control.GetPath()} is centred on {centre}, not ({x}, {(y?.ToString(CultureInfo.InvariantCulture) ?? "any")}); rect {control.GetGlobalRect()}");
    }

    /// <summary>Every visible Control under root lies inside 0-1920 x 0-1080. Descendants of a ScrollContainer are exempt; the container itself is checked.</summary>
    private static void CheckOnScreen(string screen, Node root)
    {
        foreach (Control control in Controls(root).Where(c => c.IsVisibleInTree()))
        {
            bool scrolled = false;
            for (Node? parent = control.GetParent(); parent is not null && parent != root.GetParent(); parent = parent.GetParent())
            {
                if (parent is ScrollContainer)
                {
                    scrolled = true;
                    break;
                }
            }

            Rect2 rect = control.GetGlobalRect();
            Check(scrolled || (rect.Position.X >= -0.5f && rect.End.X <= 1920.5f && rect.Position.Y >= -0.5f && rect.End.Y <= 1080.5f),
                $"{screen}: {control.GetPath()} is off screen; rect {rect}");
        }
    }

    /// <summary>Every item of the option button fits unclipped: its unwrapped width in the button's font, plus the content margins and the arrow, is at most the button width.</summary>
    private static void CheckOptionItemsFit(string screen, OptionButton button)
    {
        Font font = button.GetThemeFont("font");
        int size = button.GetThemeFontSize("font_size");
        StyleBox box = button.GetThemeStylebox("normal");
        float chrome = box.GetContentMargin(Side.Left) + box.GetContentMargin(Side.Right) + button.GetThemeIcon("arrow").GetWidth();
        for (int i = 0; i < button.ItemCount; i++)
        {
            float need = font.GetStringSize(button.GetItemText(i), HorizontalAlignment.Left, -1, size).X + chrome;
            Check(need <= button.Size.X + 0.5f, $"{screen}: {button.GetPath()} item '{button.GetItemText(i)}' needs {need}, the button is {button.Size.X} wide");
        }
    }

    private static IEnumerable<Control> Controls(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is Control control)
            {
                yield return control;
            }

            foreach (Control nested in Controls(child))
            {
                yield return nested;
            }
        }
    }

    private static Label? LabelWithText(Node node, string text) => Labels(node).FirstOrDefault(l => l.Text == text);

    /// <summary>S19: the Neon theme is applied at the root, resolves the cyan buttons and Exo 2, defines every variation on its documented base, keeps every themed font size at 18 or above, and the backdrop sits first and ignores the mouse.</summary>
    private IEnumerable<bool> NeonThemeScenario()
    {
        _scenario = "S19";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        // The theme is merged into the engine default, so it reaches Controls under a CanvasLayer under a plain Node too.
        var layer = new CanvasLayer();
        var button = new Button { Text = "probe" };
        layer.AddChild(button);
        Router.Current!.AddSibling(layer);
        var normal = button.GetThemeStylebox("normal") as StyleBoxFlat;
        Check(normal is not null, "a plain Button does not resolve a StyleBoxFlat normal style");
        Color border = normal!.BorderColor;
        Check(Mathf.IsEqualApprox(border.R, NeonPalette.Cyan.R, 0.01f) && Mathf.IsEqualApprox(border.G, NeonPalette.Cyan.G, 0.01f)
            && Mathf.IsEqualApprox(border.B, NeonPalette.Cyan.B, 0.01f) && Mathf.IsEqualApprox(border.A, 0.55f, 0.01f), $"the Button border is {border}, not cyan at 0.55");
        Font buttonFont = button.GetThemeFont("font");
        Check(buttonFont is FontVariation { BaseFont: FontFile body } && body.FontName.Contains("Exo"), "a plain Button does not resolve Exo 2");
        Check(button.GetThemeFontSize("font_size") == 28, "a Button under a CanvasLayer is not 28 units");

        var option = new OptionButton();
        layer.AddChild(option);
        option.AddItem("one");
        Check(option.GetThemeFontSize("font_size") == 28, "an OptionButton is not 28 units");
        Check(option.GetThemeStylebox("normal") is StyleBoxFlat { BorderColor.A: > 0.54f and < 0.56f }, "an OptionButton does not resolve the Neon normal box");
        PopupMenu popup = option.GetPopup();
        Check(popup.GetThemeStylebox("panel") is StyleBoxFlat { BorderWidthTop: 2 } && popup.GetThemeFontSize("font_size") == 24, "the OptionButton popup does not resolve the Neon PopupMenu style");

        var loose = new Label { Text = "unparented" };
        Check(loose.GetThemeFontSize("font_size") >= 18 && loose.GetThemeFont("font") is FontVariation { BaseFont: FontFile looseFont } && looseFont.FontName.Contains("Exo"), "a Label with no parent is not Exo 2 at 18 or more");
        loose.Free();

        var strip = new PanelContainer { ThemeTypeVariation = NeonTheme.StripPanel };
        layer.AddChild(strip);
        var stripBox = (StyleBoxFlat)strip.GetThemeStylebox("panel");
        Check(stripBox.ShadowSize + stripBox.ShadowOffset.Y <= 12, "the strip glow reaches past 12 units");
        layer.QueueFree();

        // The primary button is a rounded 9-slice with a glow ring: cyan on the left, magenta on the right, a clear outer corner, and a content rect unchanged by the glow.
        var primaryBox = NeonTheme.Build().GetStylebox("normal", NeonTheme.PrimaryButton) as StyleBoxTexture;
        Check(primaryBox is { Texture: not null, ExpandMarginLeft: > 0f }, "the primary button is not a StyleBoxTexture with a glow expand margin");
        Image art = primaryBox!.Texture!.GetImage();
        int mid = art.GetHeight() / 2;
        Color left = art.GetPixel(20, mid);
        Color right = art.GetPixel(43, mid);
        Check(left.B > 0.9f && left.R < 0.2f && right.R > 0.9f && right.G < 0.4f, $"the primary button does not read cyan to magenta (left {left}, right {right})");
        Check(art.GetPixel(0, 0).A < 0.05f && art.GetPixel(art.GetWidth() / 2, 0).A < 0.1f, "the primary button texture has no clear outer corner");
        Check(art.GetPixel(16, mid).A > 0.9f && art.GetPixel(6, mid).A is > 0.05f and < 0.8f, "the primary button texture has no soft glow outside its rounded body");

        Check(NeonFonts.Display(900) is FontVariation { BaseFont: FontFile display } && display.FontName.Contains("Orbitron"), "Display(900) is not Orbitron");
        Check(ReferenceEquals(NeonFonts.Display(900), NeonFonts.Display(900)), "Display(900) is not cached");

        // The variation dictionaries differ per weight, and the glyph advances really change (widths are computed headless).
        var heavy = (FontVariation)NeonFonts.Display(900);
        var medium = (FontVariation)NeonFonts.Display(500);
        long wghtTag = TextServerManager.GetPrimaryInterface().NameToTag("wght");
        Check(heavy.VariationOpentype.ContainsKey(wghtTag) && medium.VariationOpentype.ContainsKey(wghtTag), "the wght tag is missing from the variation dictionary");
        Check((float)heavy.VariationOpentype[wghtTag] > (float)medium.VariationOpentype[wghtTag], "Display(900) and Display(500) carry the wrong wght values");
        float heavyWidth = heavy.GetStringSize("PRECISION ARENA 0123", HorizontalAlignment.Left, -1, 40).X;
        float mediumWidth = medium.GetStringSize("PRECISION ARENA 0123", HorizontalAlignment.Left, -1, 40).X;
        Check(heavyWidth > mediumWidth + 1f, $"weight 900 is not wider than weight 500 ({heavyWidth} vs {mediumWidth}): the variation axis is not applied");

        Theme theme = NeonTheme.Build();
        Check(NeonTheme.Variations.Count >= 15, "the theme lists too few variations");
        foreach ((string name, string baseType) in NeonTheme.Variations)
        {
            Check(theme.GetTypeVariationBase(name) == baseType, $"variation {name} has base '{theme.GetTypeVariationBase(name)}', not '{baseType}'");
        }

        foreach (string type in theme.GetFontSizeTypeList())
        {
            foreach (string item in theme.GetFontSizeList(type))
            {
                int size = theme.GetFontSize(item, type);
                Check(size >= 18, $"{type}/{item} font size {size} is below the 18 unit floor");
            }
        }

        Node backdrop = _main.GetChild(0);
        Check(backdrop is Backdrop { MouseFilter: Control.MouseFilterEnum.Ignore }, "the backdrop is not Main's first child with MouseFilter Ignore");

        // The main menu: gradient title, primary Start, a centred column, and a long startup message that wraps inside 900 units.
        yield return true;
        MainMenu menu = Screen<MainMenu>();
        Label? title = Labels(menu).FirstOrDefault(l => l.Text == "Precision Arena" && l.ThemeTypeVariation == NeonTheme.TitleGradientLabel);
        Check(title is not null, "the menu title does not use the TitleGradientLabel variation");
        Check(ReferenceEquals(title!.Material, TitleGradient.Material()), "the menu title does not carry the TitleGradient material");
        Label? glowTitle = Labels(menu).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.TitleGlow);
        Check(glowTitle is not null && glowTitle.Text == title.Text && glowTitle.Material is null && glowTitle.ShowBehindParent && glowTitle.GetParent() == title, "the title glow label is missing, has a material, has other text or is not drawn behind the title");
        Check(!title.HasThemeColorOverride("font_color") && !glowTitle!.HasThemeColorOverride("font_color"), "a title label carries a font colour override");
        Check(title.GetThemeConstant("shadow_outline_size") == 0 && title.GetThemeColor("font_shadow_color").A == 0f, "the gradient title label has a shadow or outline of its own");
        Check(menu.StartButton.ThemeTypeVariation == NeonTheme.PrimaryButton, "the Start button is not the PrimaryButton variation");
        CheckCentred("Menu", menu.Content);

        string longMessage = new('m', 300);
        Router.ShowMenu(longMessage);
        for (int i = 0; i < 4; i++)
        {
            yield return true;
        }

        MainMenu withMessage = Screen<MainMenu>();
        Check(withMessage.Message == longMessage && withMessage.MessageLabel is not null, "the long message menu did not appear");
        Rect2 box = withMessage.MessageLabel!.GetGlobalRect();
        CheckOnScreen("Menu", withMessage);
        Check(box.Size.X <= 900.5f, $"the long message is {box.Size.X} wide, over 900");
        CheckCentred("Menu", withMessage.MessageLabel);
        CheckCentred("Menu", withMessage.Content);

        foreach (bool s in PracticeStripChecks())
        {
            yield return s;
        }

        foreach (bool s in AbortedResultsChecks())
        {
            yield return s;
        }

        foreach (bool s in LongRecordResultsChecks())
        {
            yield return s;
        }
    }

    /// <summary>S19 (results screen): a new personal best with a long save message shows the badge and the wrapped record line, both inside the panel.</summary>
    private IEnumerable<bool> LongRecordResultsChecks()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        var result = new SessionResultDto
        {
            RoundId = 2,
            Origin = "local",
            Terminal = SessionStates.Completed,
            AbortReason = null,
            RulesHash = string.Empty,
            RulesetVersion = 1,
            SimulationVersion = 1,
            ProtocolVersion = 1,
            Hits = 24,
            Misses = 3,
            Expired = 33,
            Rejected = 0,
            Score = 2400,
            AccuracyBasisPoints = 8889,
            MedianAcquisitionTicks = 25,
            MeanAcquisitionTicksX1000 = 27_500,
        };
        var summary = new PracticeSummary(2, "2026-11-23T00:00:00Z", "local", PracticeSummary.Completed, null, null, "custom", "Moving", string.Empty, 1, 1, "mouse", 64, 360, 24, 3, 33, 0, 2400, 8889, 25, 27_500);
        string message = string.Concat(Enumerable.Repeat("could not write the history file, ", 8));
        Router.ShowResults(new ResultsModel(result, request, rules, new RecordOutcome(false, message, true, null, summary)));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        ResultsScreen results = Screen<ResultsScreen>();
        Check(message.Length >= 200, "the test message is too short");
        Label? record = Labels(results).FirstOrDefault(l => l.Text == results.RecordText);
        Label? badge = Labels(results).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.BadgeLabel);
        Check(record is not null && record.Text.Contains(message.Trim()) && record.IsVisibleInTree(), "the record line is hidden on a new best");
        Check(badge is not null && badge.IsVisibleInTree(), "the badge is hidden on a new best");
        Rect2 panel = results.Panel.GetGlobalRect();
        Check(panel.Encloses(record!.GetGlobalRect()) && panel.Encloses(badge!.GetGlobalRect()), "the badge or record line leaves the panel");
        Check(record.AutowrapMode == TextServer.AutowrapMode.WordSmart && record.GetGlobalRect().Size.X <= 900.5f, "the long record line does not wrap at 900");
        ResultsPanelChecks(results);
    }

    private static void ResultsPanelChecks(ResultsScreen results)
    {
        CheckCentred("Results", results.Panel);
        CheckOnScreen("Results", results);
        Label? score = Labels(results).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.ScoreLabel);
        Check(score is not null && score.Text == DisplayFormat.Score(results.Model.Result.Score), $"the score label reads '{score?.Text}'");
        Label? badge = Labels(results).FirstOrDefault(l => l.ThemeTypeVariation == NeonTheme.BadgeLabel);
        Check(badge is not null && badge.Visible == (results.Model.Record?.NewPersonalBest == true), "the badge is not visible exactly for a new personal best");
        Check(Labels(results).All(l => !l.HasThemeFontSizeOverride("font_size") && !l.HasThemeColorOverride("font_color")), "a results label carries a raw style override");
    }

    /// <summary>S19 (results screen): the longest abort title wraps inside the panel and the panel stays on screen. Built from a constructed result (with big numbers), since the harness cannot stall the game clock.</summary>
    private IEnumerable<bool> AbortedResultsChecks()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        var aborted = new SessionResultDto
        {
            RoundId = 1,
            Origin = "local",
            Terminal = SessionStates.Aborted,
            AbortReason = "timingDiscontinuity",
            RulesHash = string.Empty,
            RulesetVersion = 1,
            SimulationVersion = 1,
            ProtocolVersion = 1,
            Hits = 9_999,
            Misses = 12,
            Expired = 3,
            Rejected = 0,
            Score = 720_000,
            AccuracyBasisPoints = 10_000,
            MedianAcquisitionTicks = 25,
            MeanAcquisitionTicksX1000 = 27_500,
        };
        Router.ShowResults(new ResultsModel(aborted, request, rules, null));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        ResultsScreen results = Screen<ResultsScreen>();
        const string title = "Round aborted: the game stalled for more than 250 ms";
        Label? heading = Labels(results).FirstOrDefault(l => l.Text == title);
        Check(heading is not null && heading.ThemeTypeVariation == NeonTheme.HeadingLabel, "the aborted heading is missing");
        Rect2 panel = results.Panel.GetGlobalRect();
        Rect2 text = heading!.GetGlobalRect();
        Check(panel.Encloses(text), $"the aborted heading {text} leaves the panel {panel}");
        Check(heading.AutowrapMode == TextServer.AutowrapMode.WordSmart && text.Size.X <= 900.5f, "the long aborted heading does not wrap at 900");
        ResultsPanelChecks(results);

        Router.ShowResults(new ResultsModel(aborted with { AbortReason = "focusLoss" }, request, rules, null));
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        yield return true;
        results = Screen<ResultsScreen>();
        Label? shortHeading = Labels(results).FirstOrDefault(l => l.Text == "Round aborted: focus lost");
        Check(shortHeading is not null && shortHeading.AutowrapMode == TextServer.AutowrapMode.Off, "the short aborted heading wraps or is missing");
        Check(results.Panel.GetGlobalRect().Size.X < 1000f, $"a short-abort results panel is {results.Panel.GetGlobalRect().Size.X} wide");
        ResultsPanelChecks(results);
    }

    /// <summary>S19 (practice screen): the countdown sits on (960, 540), the strip is 96 high with the timer on x = 960 and a time bar that follows the remaining time, long strip text and huge numbers stay clear of the timer, and the target look resolves and draws.</summary>
    private IEnumerable<bool> PracticeStripChecks()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 64, 360);
        Router.ShowPractice(request);
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        PracticeScreen practice = Screen<PracticeScreen>();
        Hud hud = practice.Hud;
        Check(practice.LastSnapshot?.State == SessionStates.Countdown, "the practice screen is not counting down");
        CheckCentred("Countdown", hud.CountdownLabel, 960f, 540f);
        Label? ready = LabelWithText(hud, "GET READY");
        Check(ready is not null && ready.IsVisibleInTree(), "GET READY is not visible during the countdown");
        Check(LabelWithText(hud, "Moving: any direction · r=64, 3.00 s") is not null, "the strip does not show the configuration");

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running && practice.LastSnapshot.Tick > 120, "the running strip"))
        {
            yield return s;
        }

        Check(hud.Timer.IsVisibleInTree() && !hud.CountdownLabel.IsVisibleInTree() && !ready!.IsVisibleInTree(), "the countdown is still shown while running");
        CheckCentred("Round", hud.Timer);
        Check(Mathf.Abs(hud.Strip.GetGlobalRect().Size.Y - ArenaLayout.HudHeight) <= 0.5f, $"the strip is {hud.Strip.GetGlobalRect().Size.Y} high, not {ArenaLayout.HudHeight}");
        PublicRulesetDto rules = RulesetCatalog.Describe(request)!;
        double fraction = HudStats.From(practice.LastSnapshot!, rules).RemainingFraction;
        Check(Mathf.Abs(hud.TimeBar.Size.X - (float)(fraction * ArenaLayout.Width)) <= 2f, $"the time bar is {hud.TimeBar.Size.X} wide, not {fraction * ArenaLayout.Width}");
        Check(hud.TimeBar.Size.X < ArenaLayout.Width - 10f, "the time bar did not shrink");

        // Review Focus 1 and 4: the long configuration and the largest numbers must not touch the timer.
        var layer = new CanvasLayer();
        var probe = new Hud();
        layer.AddChild(probe);
        practice.AddSibling(layer);
        probe.SetMode("Moving: any direction · r=64, 3.00 s");
        var big = new SessionSnapshot
        {
            RoundId = 1,
            State = SessionStates.Running,
            Tick = 100,
            SnapshotId = 1,
            RulesHash = string.Empty,
            Targets = Array.Empty<VisibleTargetDto>(),
            Hits = 9_999,
            Misses = 0,
            Expired = 0,
        };
        probe.Apply(big, rules);
        yield return true;
        yield return true;
        Check(probe.ScoreText == "999,900", $"the huge score reads '{probe.ScoreText}'");
        Check(LabelWithText(probe, "100.00%") is not null && LabelWithText(probe, "9,999") is not null, "the huge numbers are not shown");
        Rect2 timer = probe.Timer.GetGlobalRect();
        Rect2 left = probe.Left.GetGlobalRect();
        Rect2 stats = probe.Stats.GetGlobalRect();
        Check(!left.Intersects(timer) && !stats.Intersects(timer), $"the strip groups overlap the timer: left {left}, stats {stats}, timer {timer}");
        CheckCentred("Round (long strip text)", probe.Timer);
        CheckOnScreen("Round (long strip text)", probe);

        layer.QueueFree();

        // The target look registry and the view that draws through it.
        Check(TargetLooks.Resolve("nope").Id == "orange" && TargetLooks.Resolve(TargetLooks.DefaultId).Id == "orange", "an unknown look does not fall back to orange");
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot!.Targets.Count == 1, "a target"))
        {
            yield return s;
        }

        yield return true;
        yield return true;
        TargetView targetView = practice.Arena.Target;
        Check(targetView.Look.Id == "orange" && targetView.DrawCount > 0, $"the target view did not draw through the orange look ({targetView.DrawCount} draws)");
    }

    /// <summary>S18: the practice pointer captures the mouse for the countdown and round, scales motion by the sensitivity, keeps a trail, and frees the mouse on every exit path.</summary>
    private IEnumerable<bool> PracticePointerScenario()
    {
        _scenario = "S18";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.UpdateSettings(_main.Services.Settings with { SensitivityHundredths = 150, CursorTrail = true }) is null, "could not save the S18 settings");
        foreach (string exit in new[] { "results", "escape", "restart", "focus", "resize" })
        {
            Click(Ui.Centre(Screen<MainMenu>().StartButton));
            foreach (bool s in WaitFor<PracticeScreen>())
            {
                yield return s;
            }

            yield return true;
            PracticeScreen practice = Screen<PracticeScreen>();
            PracticePointer pointer = practice.Pointer;
            Check(pointer.Captured && pointer.RequestedMode == Input.MouseModeEnum.Captured, $"{exit}: the countdown did not capture the mouse");
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
            {
                yield return s;
            }

            Check(pointer.Captured && pointer.RequestedMode == Input.MouseModeEnum.Captured, $"{exit}: the mouse is not captured while running");
            pointer.Place(new Vector2(500, 500));
            Motion(20, 0);
            Check(Mathf.IsEqualApprox(pointer.Position.X, 530f) && Mathf.IsEqualApprox(pointer.Position.Y, 500f), $"{exit}: sensitivity 150 moved (20, 0) to {pointer.Position}");
            Check(pointer.TrailCount > 0, $"{exit}: no trail after motion");

            // Headless Godot may not report the mode it was given, so release is asserted on the pointer's own state,
            // recorded at the moment it leaves the tree (not just on Input.MouseMode).
            bool? freed = null;
            Input.MouseModeEnum? modeAtExit = null;
            pointer.TreeExited += () =>
            {
                freed = !pointer.Captured;
                modeAtExit = pointer.RequestedMode;
            };
            switch (exit)
            {
                case "results":
                    foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
                    {
                        yield return s;
                    }

                    break;
                case "escape":
                    Key(Godot.Key.Escape);
                    break;
                case "restart":
                    Key(Godot.Key.R);
                    yield return true;
                    Check(pointer.Captured, "restart released the mouse");
                    foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restart"))
                    {
                        yield return s;
                    }

                    Key(Godot.Key.Escape);
                    break;
                case "focus":
                    practice.OnFocusLost();
                    Check(!pointer.Captured && pointer.RequestedMode == Input.MouseModeEnum.Visible, "focus loss did not free the mouse");
                    break;
                default:
                    GetTree().Root.EmitSignal(Window.SignalName.SizeChanged);
                    Check(!pointer.Captured && pointer.RequestedMode == Input.MouseModeEnum.Visible, "a resize did not free the mouse");
                    break;
            }

            for (int i = 0; i < 10 && IsInstanceValid(practice) && practice.IsInsideTree(); i++)
            {
                yield return true;
            }

            yield return true;
            Check(freed == true && modeAtExit == Input.MouseModeEnum.Visible, $"leaving by {exit}: freed={freed?.ToString() ?? "never left"}, mode at exit={modeAtExit?.ToString() ?? "never left"}");
            Check(Input.MouseMode == Input.MouseModeEnum.Visible, $"after leaving by {exit} the mouse mode is {Input.MouseMode}");
            if (Router.Current is ResultsScreen results)
            {
                Click(Ui.Centre(results.MenuButton));
            }

            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }
        }

        Check(_main.Services.UpdateSettings(_main.Services.Settings with { SensitivityHundredths = 100, CursorTrail = false }) is null, "could not restore the settings");
    }

    /// <summary>S17: the regrouped Settings screen: section order, sensitivity box, cursor options applied on leaving, the Chaos note, mouse restored on every exit path, image import messages, and a hand-edited settings.cfg.</summary>
    private IEnumerable<bool> SettingsScreenScenario()
    {
        _scenario = "S17";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        foreach (bool s in OpenSettings())
        {
            yield return s;
        }

        SettingsScreen settings = Screen<SettingsScreen>();
        string[] sections = Labels(settings).Select(l => l.Text).Where(t => t is "PRACTICE" or "MOUSE & CURSOR" or "DISPLAY & SOUND" or "DATA").ToArray();
        Check(sections.SequenceEqual(new[] { "PRACTICE", "MOUSE & CURSOR", "DISPLAY & SOUND", "DATA" }), $"section labels are [{string.Join(", ", sections)}]");
        CheckSettingsLayout(settings);
        Check(settings.Mode.ItemCount == 4, "the mode dropdown does not list four modes");
        Check(settings.CursorLook.ItemCount == CursorLooks.All.Count, "the look dropdown does not list every look");
        Check(!settings.ChooseImageButton.Visible, "Choose image is visible for a built-in look");

        settings.SensitivityBox.Text = "2.346";
        settings.SensitivityBox.EmitSignal(LineEdit.SignalName.TextSubmitted, "2.346");
        Check(settings.SensitivityBox.Text == "2.35", $"the sensitivity box shows '{settings.SensitivityBox.Text}', not 2.35");
        Check(Mathf.IsEqualApprox((float)settings.Sensitivity.Value, 235f), "the sensitivity slider does not read 235");

        settings.CursorLook.Select(1);
        settings.CursorLook.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
        settings.CursorSize.Value = 64;
        settings.CursorTrail.ButtonPressed = true;

        Label chaosNote = LabelWithText(settings, "Chaos targets stay until hit") ?? throw new SmokeFailure("the Chaos note label is missing");
        Check(!chaosNote.Visible, "the Chaos note shows for a non-Chaos mode");
        settings.Mode.Select((int)PracticeMode.Chaos);
        settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Chaos);
        Check(chaosNote.Visible, "the Chaos note is hidden for Chaos");
        settings.Mode.Select((int)PracticeMode.Static);
        settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Static);
        Check(!chaosNote.Visible, "the Chaos note stays after leaving Chaos");

        Click(Ui.Centre(settings.BackButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        PracticeSettings saved = _main.Services.Settings;
        Check(saved.SensitivityHundredths == 235 && saved.CursorLook == "glow" && saved.CursorSize == 64 && saved.CursorTrail, $"settings after Back: {saved}");
        Check(_main.Pointer.AppliedLookId == "glow", $"the menu pointer look is '{_main.Pointer.AppliedLookId}', not glow");

        // The preview hides the mouse while hovered; every way out must give the pointer back.
        foreach (string exit in new[] { "escape", "back", "focus", "exit" })
        {
            foreach (bool s in OpenSettings())
            {
                yield return s;
            }

            settings = Screen<SettingsScreen>();
            settings.Preview.OnMouseEntered();
            Check(settings.Preview.HidingMouse, "hovering the preview did not hide the mouse");
            // Headless Godot does not report a mouse mode it was given, so "hidden" is asserted on the preview's own state.
            // Record the preview's state at the moment it leaves the tree, so _ExitTree's release is what is tested.
            CursorPreview preview = settings.Preview;
            bool? releasedAtExit = null;
            preview.TreeExited += () => releasedAtExit = !preview.HidingMouse;
            switch (exit)
            {
                case "escape":
                    Key(Godot.Key.Escape);
                    break;
                case "back":
                    Click(Ui.Centre(settings.BackButton));
                    break;
                case "focus":
                    settings.Preview.Notification((int)Node.NotificationApplicationFocusOut);
                    Check(!settings.Preview.HidingMouse && Input.MouseMode == Input.MouseModeEnum.Visible, "focus loss did not restore the pointer");
                    settings.Preview.OnMouseEntered();
                    Key(Godot.Key.Escape);
                    break;
                default:
                    settings.Preview.OnMouseExited();
                    Check(!settings.Preview.HidingMouse && Input.MouseMode == Input.MouseModeEnum.Visible, "leaving the preview did not restore the pointer");
                    settings.Preview.OnMouseEntered();
                    Key(Godot.Key.Escape);
                    break;
            }

            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }

            yield return true;
            Check(releasedAtExit == true, $"leaving Settings by {exit} (releasedAtExit={releasedAtExit?.ToString() ?? "never left"}) did not release the preview's hidden mouse");
            Check(Input.MouseMode == Input.MouseModeEnum.Visible, $"after leaving by {exit} the mouse mode is {Input.MouseMode}");
        }

        foreach (bool s in OpenSettings())
        {
            yield return s;
        }

        settings = Screen<SettingsScreen>();
        string temp = Path.Combine(_dataDirectory, "s17-temp");
        Directory.CreateDirectory(temp);
        try
        {
            string big = Path.Combine(temp, "big.png");
            Check(Image.CreateEmpty(600, 600, false, Image.Format.Rgba8).SavePng(big) == Error.Ok, "could not write the 600x600 test PNG");
            settings.ImportCursorImage(big);
            Check(settings.ImportMessage == "The image must be 16 to 512 pixels on each side.", $"import message is '{settings.ImportMessage}'");
            Check(LabelWithText(settings, "The image must be 16 to 512 pixels on each side.") is { Visible: true }, "the import message is not shown");
            int custom = CursorLooks.All.Select(l => l.Id).ToList().IndexOf("custom");
            settings.CursorLook.Select(custom);
            settings.CursorLook.EmitSignal(OptionButton.SignalName.ItemSelected, (long)custom);
            Check(settings.ChooseImageButton.Visible, "Choose image is hidden for the custom look");
            Check(LabelWithText(settings, "Custom images may look blurry or off at some sizes.") is { Visible: true }, "the custom image note is not shown");

            // Worst case for height: every optional note is showing at once (Chaos note, custom note, import message).
            settings.Mode.Select((int)PracticeMode.Chaos);
            settings.Mode.EmitSignal(OptionButton.SignalName.ItemSelected, (long)PracticeMode.Chaos);
            Check(LabelWithText(settings, "Chaos targets stay until hit") is { Visible: true }, "the Chaos note is hidden for Chaos");
            yield return true;
            CheckSettingsLayout(settings);

            // A hand-edited settings.cfg: out-of-range or unknown values fall back to defaults and are named.
            string bad = Path.Combine(temp, "bad");
            Directory.CreateDirectory(bad);
            File.WriteAllText(Path.Combine(bad, SettingsStore.FileName), "[mouse]\nsensitivity_hundredths=7\n\n[cursor]\nsize=37\nstyle=\"../x\"\n");
            (PracticeSettings loaded, string? message) = new SettingsStore(bad).Load();
            Check(loaded.SensitivityHundredths == 100 && loaded.CursorSize == 40 && loaded.CursorLook == "ring", $"hand-edited settings loaded as {loaded}");
            Check(message is not null && message.Contains("SensitivityHundredths") && message.Contains("CursorSize") && message.Contains("CursorLook"), $"reset message is '{message}'");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        // Text typed but never submitted must still count when Escape leaves the screen.
        settings.SensitivityBox.Text = "3.21";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.Settings.SensitivityHundredths == 321, $"unsubmitted sensitivity text was lost on Escape: {_main.Services.Settings.SensitivityHundredths}");
    }

    /// <summary>S16: a valid PNG imports and shows as the custom look and menu pointer; oversized, header-only bomb, non-PNG and over-1-MiB files are refused and leave the stored file alone; a missing stored file falls back to ring.</summary>
    private IEnumerable<bool> CustomCursorImport()
    {
        _scenario = "S16";
        CustomCursorImage custom = _main.Services.CustomCursor;
        string temp = Path.Combine(_dataDirectory, "s16-temp");
        Directory.CreateDirectory(temp);
        try
        {
            string valid = Path.Combine(temp, "valid.png");
            Check(Image.CreateEmpty(64, 64, false, Image.Format.Rgba8).SavePng(valid) == Error.Ok, "could not write the 64x64 test PNG");
            Check(custom.Import(valid) is null, "a valid 64x64 PNG was refused");
            Check(File.Exists(custom.StoredPath), "the stored custom.png does not exist after import");
            Check(custom.Texture is not null && custom.Image is not null, "no texture after import");
            Check(CursorLooks.Resolve("custom").Id == "custom", "custom did not resolve to custom after import");
            _main.Pointer.Apply(_main.Services.Settings with { CursorLook = "custom" });
            Check(_main.Pointer.AppliedLookId == "custom", "the menu pointer did not apply the custom look");
            byte[] stored = File.ReadAllBytes(custom.StoredPath);

            Image wide = Image.CreateEmpty(64, 16, false, Image.Format.Rgba8);
            wide.Fill(Colors.White);
            Image fitted = MenuPointer.FitCentered(wide, 40);
            Check(fitted.GetWidth() == 40 && fitted.GetHeight() == 40, "FitCentered did not return a square of the pointer size");
            Rect2I box = fitted.GetUsedRect();
            Check(Math.Abs(box.Size.X - 40) <= 1 && Math.Abs(box.Size.Y - 10) <= 1, $"FitCentered bounding box is {box.Size}, not 40x10");
            Check(Math.Abs(box.Position.X + box.Size.X / 2 - 20) <= 1 && Math.Abs(box.Position.Y + box.Size.Y / 2 - 20) <= 1, "FitCentered did not centre the image");

            string big = Path.Combine(temp, "big.png");
            Check(Image.CreateEmpty(600, 600, false, Image.Format.Rgba8).SavePng(big) == Error.Ok, "could not write the 600x600 test PNG");
            Check(custom.Import(big) == "The image must be 16 to 512 pixels on each side.", "600x600 was not refused with the size message");

            string bomb = Path.Combine(temp, "bomb.png");
            byte[] header = new byte[33];
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0x4E, 0x20, 0, 0, 0x4E, 0x20 }.CopyTo(header, 0);
            File.WriteAllBytes(bomb, header);
            Check(custom.Import(bomb) == "The image must be 16 to 512 pixels on each side.", "the 20000x20000 header-only file was not refused from its header");

            string text = Path.Combine(temp, "text.png");
            File.WriteAllBytes(text, System.Text.Encoding.UTF8.GetBytes("this is not a png file at all, just text"));
            Check(custom.Import(text) == "The file is not a PNG image.", "non-PNG bytes were not refused");

            string huge = Path.Combine(temp, "huge.png");
            File.WriteAllBytes(huge, new byte[1_048_577]);
            Check(custom.Import(huge) == "The image is larger than 1 MiB.", "a file over 1 MiB was not refused");

            foreach (string odd in new[] { Path.Combine(temp, "bad\0name.png"), Path.Combine(temp, "bad|name.png"), new string('x', 400) + ".png" })
            {
                string? oddMessage = null;
                try
                {
                    oddMessage = custom.Import(odd);
                }
                catch (Exception ex)
                {
                    throw new SmokeFailure($"Import threw {ex.GetType().Name} for an odd path");
                }

                Check(oddMessage is not null, "an odd path was accepted");
            }

            Check(File.ReadAllBytes(custom.StoredPath).SequenceEqual(stored), "a refused import changed the stored file");
            Check(!File.Exists(custom.StoredPath + ".tmp"), "a temp file was left behind");

            File.Delete(custom.StoredPath);
            Check(custom.Load() is null, "Load reported a problem when no file exists");
            Check(CursorLooks.Resolve("custom").Id == "ring", "custom did not fall back to ring without a stored file");
            _main.Pointer.Apply(_main.Services.Settings with { CursorLook = "custom" });
            Check(_main.Pointer.AppliedLookId == "ring", "the menu pointer did not fall back to ring");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }

        yield return true;
    }

    /// <summary>S15: the look registry lists ring, glow and accent in order, unknown ids resolve to ring, and every look draws at several sizes and opacities without throwing.</summary>
    private IEnumerable<bool> CursorLookDrawing()
    {
        _scenario = "S15";
        Check(CursorLooks.All.Select(l => l.Id).SequenceEqual(new[] { "ring", "glow", "accent", "custom" }), "look ids are not ring, glow, accent, custom");
        Check(CursorLooks.All.Select(l => l.DisplayName).SequenceEqual(new[] { "Clean ring", "Soft glow", "Accent ring", "Custom image" }), "look display names differ");
        Check(CursorLooks.Resolve("nope").Id == "ring", "an unknown look id did not resolve to ring");
        LookDrawProbe probe = new();
        AddChild(probe);
        yield return true;
        yield return true;
        Check(probe.Draws > 0, "the look probe never drew");
        Check(probe.Failure is null, $"drawing a look threw: {probe.Failure}");
        probe.QueueFree();
        yield return true;
    }

    /// <summary>Throwaway canvas that draws every look at several sizes and opacities and records the first exception.</summary>
    private sealed partial class LookDrawProbe : Node2D
    {
        public int Draws { get; private set; }

        public string? Failure { get; private set; }

        public override void _Draw()
        {
            try
            {
                foreach (ICursorLook look in CursorLooks.All)
                {
                    foreach (float size in new[] { 16f, 40f, 96f })
                    {
                        foreach (float opacity in new[] { 1f, 0.25f })
                        {
                            look.Draw(this, new Vector2(200, 200), size, 1f, opacity);
                        }
                    }
                }

                Draws++;
            }
            catch (Exception ex)
            {
                Failure ??= ex.ToString();
            }
        }
    }

    /// <summary>S14: a full round completes for each new mode, Chaos expires nothing, and the history filter lists All plus the four menu names.</summary>
    private IEnumerable<bool> NewModes()
    {
        _scenario = "S14";
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        foreach (PracticeMode mode in new[] { PracticeMode.MovingAny, PracticeMode.Chaos })
        {
            MainMenu menu = Screen<MainMenu>();
            Click(Ui.Centre(menu.ModeButtons[(int)mode]));
            Click(Ui.Centre(menu.StartButton));
            foreach (bool s in WaitFor<PracticeScreen>())
            {
                yield return s;
            }

            PracticeScreen practice = Screen<PracticeScreen>();
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, $"{mode} running"))
            {
                yield return s;
            }

            foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, $"{mode} results"))
            {
                yield return s;
            }

            SessionResultDto result = Screen<ResultsScreen>().Model.Result;
            Check(result.Terminal == SessionStates.Completed, $"{mode} round ended {result.Terminal}");
            Check(_main.Services.LastRound!.SelfCheck.Passed, $"{mode} replay self-check failed");
            if (mode == PracticeMode.Chaos)
            {
                Check(result.Expired == 0, $"chaos expired {result.Expired} targets");
            }

            Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }
        }

        Click(Ui.Centre(Screen<MainMenu>().HistoryButton));
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        OptionButton filter = Screen<HistoryScreen>().Filter;
        Check(filter.ItemCount == 1 + PracticeModes.All.Count, $"history filter has {filter.ItemCount} items");
        for (int i = 0; i < PracticeModes.All.Count; i++)
        {
            Check(filter.GetItemText(i + 1) == PracticeModes.MenuName(PracticeModes.All[i]), $"filter item {i + 1} is '{filter.GetItemText(i + 1)}'");
        }
    }

    /// <summary>S11: at the samples level one round writes exactly one report whose counts match what happened; with diagnostics off nothing is written.</summary>
    private IEnumerable<bool> DiagnosticsReport()
    {
        _scenario = "S11";
        string folder = Path.Combine(_dataDirectory, DiagnosticsArchive.DirectoryName);
        Check(!Directory.Exists(folder), "diagnostics were written while they were off");
        Launch(new LaunchOptions(DiagnosticsLevel.Samples, InputAccumulation.Default, false, Array.Empty<string>()));
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Aim(practice, target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit);
        Click(new Vector2(960, 540));
        yield return true;
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot!.Targets.Count == 1, "the next target"))
        {
            yield return s;
        }

        VisibleTargetDto next = practice.LastSnapshot!.Targets.Single();
        Aim(practice, 500, 40);
        Click(new Vector2(960, 540));
        Aim(practice, next.Cx > 245_760 ? 20 : 1_900, next.Cy > 145_920 ? 120 : 1_060);
        Click(new Vector2(960, 540));
        yield return true;
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        yield return true;
        string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>();
        Check(files.Length == 1, $"expected one diagnostics report, found {files.Length} ({_main.Services.LastDiagnosticsSave?.Error})");
        ClientCore.DiagnosticsReport report = DiagnosticsSerializer.Parse(File.ReadAllBytes(files[0]));
        SessionResultDto result = Screen<ResultsScreen>().Model.Result;
        Check(report.RoundId == result.RoundId && report.Terminal == SessionStates.Completed, $"report is for {report.RoundId}/{report.Terminal}");
        Check(report.Shots is { Submitted: 2, Resolved: 2, Unresolved: 0 }, $"shots {report.Shots.Submitted}/{report.Shots.Resolved}/{report.Shots.Unresolved}");
        Check(report.Shots.Submitted == result.Hits + result.Misses + result.Rejected, "shot counts differ from the result");
        Check(report.Input is { TapPresses: 3, RouterSubmitted: 2, RouterIgnoredOutsideArena: 1, Consistent: true }, $"input {report.Input.TapPresses}/{report.Input.RouterSubmitted}/{report.Input.RouterIgnoredOutsideArena}");
        Check(report.Samples is { Count: 6 } && report.Input.Press!.Total == 3 && report.Input.Release!.Total == 3, $"samples {report.Samples?.Count}");
        Check(report.Frames.IntervalUs.Count > 0 && report.Pumps.DurationUs.Count > 0, "no frame or pump timing");
        Check(report.Environment.Diagnostics == "samples", $"environment says {report.Environment.Diagnostics}");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>S12: Initialize once; BeginRound and EndRound once per round that reached Running; none for a countdown abort; a throwing session leaves practice working.</summary>
    private IEnumerable<bool> ProtectionLifecycle()
    {
        _scenario = "S12";
        var spy = new SpyProtection();
        Launch(protection: spy);
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        long round = Screen<PracticeScreen>().RoundId;
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        Check(string.Join(",", spy.Calls) == $"init,begin {round},end {round}", $"calls were {string.Join(",", spy.Calls)}");

        Launch(protection: new SpyProtection { ThrowOnBegin = true });
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results with a failed protection session"))
        {
            yield return s;
        }

        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "the round did not complete");
        Check(_main.Services.Protection.Status.State == ProtectionState.Failed, $"status is {_main.Services.Protection.Status}");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>S13: off-during-rounds turns accumulation off only while Running, and restores it at round end and when the screen leaves.</summary>
    private IEnumerable<bool> AccumulationRestore()
    {
        _scenario = "S13";
        bool original = Input.UseAccumulatedInput;
        Launch(new LaunchOptions(DiagnosticsLevel.Off, InputAccumulation.OffDuringRounds, false, Array.Empty<string>()));
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        Check(!Input.UseAccumulatedInput, "accumulation stayed on during the round");
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Input.UseAccumulatedInput == original, "accumulation was not restored after the round");
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        Check(!Input.UseAccumulatedInput, "accumulation stayed on during the second round");
        Launch();
        yield return true;
        Check(Input.UseAccumulatedInput == original, "accumulation was not restored when the screen left the tree");
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    private IEnumerable<bool> Scenarios()
    {
        // S1 + S3: static round from the menu; the Start click is not a shot; a centre click hits; results match the session.
        _scenario = "S1";
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        MainMenu menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }

        _scenario = "S3";
        Check(practice.Router.Submitted == 0 && practice.ResolvedShots == 0, $"the Start click produced a shot ({practice.Router.Submitted})");

        _scenario = "S1";
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Aim(practice, target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit);
        Click(new Vector2(960, 540));
        yield return true;
        Check(practice.LastOutcome?.Status == ShotStatuses.Hit, $"centre click was {practice.LastOutcome?.Status ?? "unresolved"}");
        Check(practice.Hud.ScoreText == "100", $"HUD shows '{practice.Hud.ScoreText}'");
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        CompletedRound round = _main.Services.LastRound!;
        Check(results.Model.Result == round.Result, "results screen differs from the session result");
        Check(results.Model.Result.Terminal == SessionStates.Completed && results.Model.Result.Score == 100, "unexpected static result");
        Check(round.SelfCheck.Passed, "replay self-check failed");
        Check(results.Model.Record is { Saved: true, NewPersonalBest: true }, $"first round not saved as a best: {results.RecordText}");
        yield return true;
        ResultsPanelChecks(results);
        Check(results.Panel.GetGlobalRect().Size.X < 1000f, $"a short-record results panel is {results.Panel.GetGlobalRect().Size.X} wide");
        Check(Labels(results).Where(l => l.Text == results.RecordText || l.Text == "Round complete").All(l => l.AutowrapMode == TextServer.AutowrapMode.Off), "a short results line wraps");

        // S2: moving round completes.
        _scenario = "S2";
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.ModeButtons[(int)PracticeMode.Moving]));
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "moving results"))
        {
            yield return s;
        }

        Check(_main.Services.LastRound!.Rules.Mode == Simulation.TargetMode.Moving, "second round was not moving");
        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "moving round did not complete");
        long previousRound = Screen<ResultsScreen>().Model.Result.RoundId;

        // S4: three restarts while running; distinct rounds, one result each, one target node, no orphans afterwards.
        _scenario = "S4";
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        int endedBefore = _main.Services.RoundsEnded;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        practice = Screen<PracticeScreen>();
        var roundIds = new HashSet<long>();
        for (int i = 0; i < 3; i++)
        {
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running before restart"))
            {
                yield return s;
            }

            roundIds.Add(practice.RoundId);
            Key(Godot.Key.R);
            yield return true;
        }

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restarts"))
        {
            yield return s;
        }

        roundIds.Add(practice.RoundId);
        Check(roundIds.Count == 4, $"expected 4 distinct rounds, saw {roundIds.Count}");
        Check(_main.Services.RoundsEnded - endedBefore == 3, $"expected 3 restart results, saw {_main.Services.RoundsEnded - endedBefore}");
        int targetViews = CountDescendants<TargetView>(practice);
        Check(targetViews == 1, $"expected one target view, found {targetViews}");

        // S5: a stale callback from an earlier round is ignored by the screen.
        _scenario = "S5";
        int resolved = practice.ResolvedShots;
        practice.Session.SubmitShot(new ShotRequest { RoundId = previousRound, Sequence = 0, CallbackTimestampUs = _clock.NowMicroseconds, X = 1000, Y = 30_000, LastSnapshotId = 0 });
        yield return true;
        Check(practice.ResolvedShots == resolved, "a stale outcome reached the screen");

        _scenario = "S4";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        Check(orphansAfter <= orphansBefore, $"orphan nodes grew from {orphansBefore} to {orphansAfter}");

        // S6: Escape aborted the round with "menu", and the summary is on disk.
        _scenario = "S6";
        PracticeSummary last = _main.Services.Recorder.History.Entries[^1];
        Check(last is { Terminal: PracticeSummary.Aborted, AbortReason: "menu" }, $"last summary is {last.Terminal}/{last.AbortReason}");
        Check(File.Exists(_main.Services.HistoryStore.MainPath), "history file was not written");

        foreach (bool s in RestartAtTheDeadline())
        {
            yield return s;
        }

        // S7: focus loss aborts a running round to results, and cancels a countdown back to the menu.
        _scenario = "S7";
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        _main.Notification((int)NotificationApplicationFocusOut);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        Check(Screen<ResultsScreen>().Model.Result.AbortReason == "focusLoss", "focus loss did not abort with focusLoss");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        _main.Notification((int)NotificationWMWindowFocusOut);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("focus lost", StringComparison.Ordinal) == true, $"countdown cancel message was '{Screen<MainMenu>().Message}'");

        // S8: a relaunch lists the saved history; a corrupted file is recovered from the backup with a message.
        _scenario = "S8";
        int saved = _main.Services.Recorder.History.Entries.Count;
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.StartupMessage is null, $"clean relaunch reported '{_main.Services.StartupMessage}'");
        Click(Ui.Centre(Screen<MainMenu>().HistoryButton));
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        Check(Screen<HistoryScreen>().RowCount == saved, $"history lists {Screen<HistoryScreen>().RowCount} of {saved}");
        File.WriteAllText(_main.Services.HistoryStore.MainPath, "{ corrupted");
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("restored", StringComparison.Ordinal) == true, $"recovery message was '{Screen<MainMenu>().Message}'");
        Check(_main.Services.Recorder.History.Entries.Count == saved - 1, $"backup held {_main.Services.Recorder.History.Entries.Count}, expected {saved - 1}");

        // S9: window-pixel clicks map to the same logical points at several window sizes; a resize during a round aborts it.
        _scenario = "S9";
        Window root = GetTree().Root;
        Vector2I original = root.Size;
        root.Size = new Vector2I(1280, 720);
        yield return true;
        if (root.Size != new Vector2I(1280, 720))
        {
            GD.Print("SMOKE NOTE S9: headless Godot ignores window size; the display matrix stays on the manual checklist.");
            yield break;
        }

        foreach (Vector2I size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080), new Vector2I(2560, 1440), new Vector2I(3840, 2160), new Vector2I(2560, 1080) })
        {
            root.Size = size;
            yield return true;
            foreach (bool s in StartRound())
            {
                yield return s;
            }

            PracticeScreen screen = Screen<PracticeScreen>();
            InputRouter input = screen.Router;
            PracticePointer pointer = screen.Pointer;
            float scale = Math.Min(size.X / 1920f, size.Y / 1080f);
            var offset = new Vector2((size.X - (1920 * scale)) / 2, (size.Y - (1080 * scale)) / 2);
            foreach (Vector2 logical in new[] { new Vector2(0.5f, 96.5f), new Vector2(1919.5f, 1079.5f), new Vector2(960.25f, 540.75f) })
            {
                // What the OS pointer reads as in viewport coordinates: the stretch maps window pixels back to the logical canvas.
                pointer.StartFromViewport(root.GetFinalTransform().AffineInverse() * (offset + (logical * scale)));
                Check(Math.Abs(pointer.Position.X - logical.X) <= 1 / 256f && Math.Abs(pointer.Position.Y - logical.Y) <= 1 / 256f, $"{size}: viewport point for {logical} started the cursor at {pointer.Position}");
            }

            // The same device motion moves the cursor the same distance whatever the window size (sensitivity 1.00).
            var from = new Vector2(960.25f, 540.75f);
            pointer.Place(from);
            Motion(100, 50);
            Check(pointer.Position.IsEqualApprox(from + new Vector2(100, 50)), $"{size}: motion (100, 50) moved the cursor to {pointer.Position}");
            foreach (Vector2 logical in new[] { new Vector2(0.5f, 96.5f), new Vector2(1919.5f, 1079.5f), from })
            {
                int before = input.Submitted;
                pointer.Place(logical);
                Click(new Vector2(960, 540));
                Check(input.Submitted == before + 1, $"{size}: a shot with the cursor at {logical} was not submitted");
                ShotRequest request = input.LastRequest!;
                Check(Math.Abs(request.X - (logical.X * 256)) <= 1 && Math.Abs(request.Y - (logical.Y * 256)) <= 1, $"{size}: logical {logical} became ({request.X}, {request.Y})");
            }

            int ignored = input.IgnoredOutsideArena;
            pointer.Place(new Vector2(500, 40));
            Click(new Vector2(960, 540));
            Check(input.IgnoredOutsideArena == ignored + 1, $"{size}: a HUD-band placement was not ignored");
            Motion(-1_000_000, 0);
            Check(pointer.Position.X == 0, $"{size}: moving far left left X at {pointer.Position.X}, so the letterbox is reachable");

            Key(Godot.Key.Escape);
            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }
        }

        foreach (bool s in StartRound())
        {
            yield return s;
        }

        root.Size = new Vector2I(1600, 900);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        ResultsScreen resized = Screen<ResultsScreen>();
        Check(resized.Model.Result.AbortReason == "failure" && resized.Model.Record?.Summary.AbortDetail == SessionErrorCodes.DisplayChanged, "a resize did not abort with displayChanged");
        root.Size = original;
    }

    /// <summary>S10: R pressed after the deadline but before the pump that would finish the round shows the completed, recorded result instead of discarding it.</summary>
    private IEnumerable<bool> RestartAtTheDeadline()
    {
        _scenario = "S10";
        int endedBefore = _main.Services.RoundsEnded;
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot is { State: SessionStates.Running, Tick: >= 7_170 } || Router.Current is not PracticeScreen, "the last 30 ticks"))
        {
            yield return s;
        }

        Check(practice.LastSnapshot!.State == SessionStates.Running, $"round left Running early ({practice.LastSnapshot.State})");
        _clock.Advance(((7_200L - practice.LastSnapshot.Tick) * 1_000_000 / 120) + 10_000);
        Key(Godot.Key.R);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        Check(results.Model.Result.Terminal == SessionStates.Completed, "the deadline round was not shown as completed");
        Check(results.Model.Record?.Summary.RoundId == results.Model.Result.RoundId, "the deadline round's record is missing from the results");
        Check(_main.Services.RoundsEnded - endedBefore == 1, $"expected one result, saw {_main.Services.RoundsEnded - endedBefore}");
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>From the menu: Start, then advance to Running.</summary>
    private IEnumerable<bool> StartRound()
    {
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }
    }

    /// <summary>A click in window pixels, transformed by the stretch like real OS input.</summary>
    private void ClickWindow(Vector2 windowPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = windowPosition, GlobalPosition = windowPosition });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = windowPosition, GlobalPosition = windowPosition });
    }

    private T Screen<T>()
        where T : Node =>
        Router.Current as T ?? throw new SmokeFailure($"expected {typeof(T).Name}, current is {Router.Current?.GetType().Name ?? "none"}");

    private IEnumerable<bool> WaitFor<T>()
        where T : Node
    {
        for (int i = 0; i < 10 && Router?.Current is not T; i++)
        {
            yield return true;
        }

        _ = Screen<T>();
    }

    private IEnumerable<bool> AdvanceUntil(Func<bool> condition, string what)
    {
        for (int i = 0; !condition(); i++)
        {
            if (i > 2_000)
            {
                throw new SmokeFailure($"timed out waiting for {what}");
            }

            _clock.Advance(FrameStepUs);
            yield return true;
        }
    }

    private void Click(Vector2 viewportPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
    }

    /// <summary>Puts the drawn cursor at a point in arena units; the click that follows only pulls the trigger.</summary>
    private static void Aim(PracticeScreen practice, float x, float y) => practice.Pointer.Place(new Vector2(x, y));

    private void Motion(float dx, float dy) =>
        GetViewport().PushInput(new InputEventMouseMotion { ScreenRelative = new Vector2(dx, dy), Relative = new Vector2(dx, dy) }, true);

    private void Key(Key key)
    {
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = false }, true);
    }

    private static int CountDescendants<T>(Node node)
        where T : Node
    {
        int count = 0;
        foreach (Node child in node.GetChildren())
        {
            count += (child is T ? 1 : 0) + CountDescendants<T>(child);
        }

        return count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure(message);
        }
    }

    private sealed class SmokeFailure(string message) : Exception(message);

    /// <summary>Records the seam calls; can throw from BeginRound.</summary>
    private sealed class SpyProtection : IProtectionSession
    {
        public bool ThrowOnBegin { get; init; }

        public List<string> Calls { get; } = new();

        public ProtectionStatus Status { get; } = new(ProtectionState.Active, "spy", null);

        public void Initialize() => Calls.Add("init");

        public void BeginRound(long roundId)
        {
            Calls.Add($"begin {roundId}");
            if (ThrowOnBegin)
            {
                throw new InvalidOperationException("spy");
            }
        }

        public void EndRound(long roundId) => Calls.Add($"end {roundId}");

        public void Dispose() => Calls.Add("dispose");
    }
}
