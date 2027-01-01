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
        probe.Apply(big, rules, HudStats.From(big, rules));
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
            CompletedRound completed = _main.Services.LastRound!;
            Check(PracticeModes.FromTargetMode(completed.Rules.Mode) == mode, $"requested {mode}, ran {completed.Rules.Mode}");
            Check(completed.SelfCheck.Passed, $"{mode} replay self-check failed");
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
        // At 200 ms per frame the round advances at most 24 ticks, below the histogram's overflow bucket.
        long advanced = report.Pumps.TicksPerPump.Select((count, ticks) => count * ticks).Sum();
        Check(report.Pumps.TicksPerPump[^1] == 0 && advanced == 7_200, $"pump histogram accounts for {advanced} of 7200 ticks");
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
        var spy = new SpyProtection { Status = new(ProtectionState.Initializing, "signed", null) };
        Launch(protection: spy);
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        long round = Screen<PracticeScreen>().LastSnapshot!.RoundId;
        spy.Status = new(ProtectionState.Degraded, "signed", "missing") { Claim = "files_changed" };
        yield return true;
        Check(Router.Current is PracticeScreen, "package warning interrupted practice");
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        Check(Screen<MainMenu>().Message?.Contains("You can still practice.") == true, "deferred package warning missing");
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
        Check(Screen<MainMenu>().Message?.Contains("You can still practice.") != true, "package warning repeated");

        var delayed = new SpyProtection { Status = new(ProtectionState.Initializing, "signed", null) };
        Launch(protection: delayed);
        Router.ShowMenu("Save unconfirmed.");
        for (int i = 0; i < 4; i++) yield return true;
        delayed.Status = new(ProtectionState.Failed, "signed", "timeout");
        for (int i = 0; i < 90 && Screen<MainMenu>().Message == "Save unconfirmed."; i++) yield return true;
        Check(Screen<MainMenu>().MessageLabel?.Text == "Save unconfirmed.\nThe game couldn't check its files. You can still practice.",
            "file check lost an existing save warning");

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

        foreach (bool step in FirstPumpAbort()) yield return step;
    }

    private IEnumerable<bool> FirstPumpAbort()
    {
        _scenario = "S12 first-pump abort";
        var spy = new SpyProtection();
        Launch(LaunchOptions.Default with { Diagnostics = DiagnosticsLevel.Samples }, protection: spy);
        foreach (bool step in WaitFor<MainMenu>()) yield return step;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool step in WaitFor<PracticeScreen>()) yield return step;

        // Hold the clock still until the session fixes the countdown epoch. Jump to tick 31,
        // beyond the 30-tick backlog limit, before any running snapshot can be presented.
        PracticeScreen practice = Screen<PracticeScreen>();
        for (int frame = 0; frame < 10 && practice.LastSnapshot is null; frame++) yield return true;
        SessionSnapshot countdown = practice.LastSnapshot ?? throw new SmokeFailure("missing countdown snapshot");
        Check(countdown.State == SessionStates.Countdown, $"expected countdown, saw {countdown.State}");
        long id = countdown.RoundId;
        _clock.Advance(3_258_334);
        foreach (bool step in WaitFor<ResultsScreen>()) yield return step;

        SessionResultDto result = Screen<ResultsScreen>().Model.Result;
        Check(result.RoundId == id && result is { Terminal: SessionStates.Aborted, AbortReason: "timingDiscontinuity" },
            $"unexpected first-pump result {result.RoundId}/{result.Terminal}/{result.AbortReason}");
        Check(spy.Calls.SequenceEqual(["init", $"begin {id}", $"end {id}"]), $"protection calls were {string.Join(", ", spy.Calls)}");
        string folder = Path.Combine(_dataDirectory, DiagnosticsArchive.DirectoryName);
        string[] files = Directory.GetFiles(folder, $"*-{id}.json");
        Check(files.Length == 1, $"expected a single report for round {id}, found {files.Length} ({_main.Services.LastDiagnosticsSave?.Error})");
        ClientCore.DiagnosticsReport report = DiagnosticsSerializer.Parse(File.ReadAllBytes(files[0]));
        Check(report.RoundId == id && report.Terminal == result.Terminal && report.AbortReason == result.AbortReason,
            $"unexpected first-pump report {report.RoundId}/{report.Terminal}/{report.AbortReason}");
        Check(report.Pumps.DurationUs.Count == 1 && report.Pumps.TicksPerPump[0] == 1 && report.Pumps.TicksPerPump.Sum() == 1,
            $"expected one zero-tick pump for round {id}");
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
        Check(_main.Services.LastRound.SelfCheck.Passed, "moving replay self-check failed");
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

            roundIds.Add(practice.LastSnapshot!.RoundId);
            Key(Godot.Key.R);
            yield return true;
        }

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restarts"))
        {
            yield return s;
        }

        long escapedId = practice.LastSnapshot!.RoundId;
        roundIds.Add(escapedId);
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
        HistoryParse onDisk = HistoryJson.Parse(File.ReadAllBytes(_main.Services.HistoryStore.MainPath));
        Check(last.RoundId == escapedId && onDisk.Kind == HistoryParseKind.Valid && onDisk.Summaries.LastOrDefault() == last,
            $"Escape round {last.RoundId} missing from saved history: {onDisk.Error}");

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

        // S9: viewport placement, device motion and virtual-cursor shots at several window sizes, then a resize abort.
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

    /// <summary>Records the seam calls; can throw from BeginRound.</summary>
    private sealed class SpyProtection : IProtectionSession
    {
        public bool ThrowOnBegin { get; init; }

        public List<string> Calls { get; } = new();

        public ProtectionStatus Status { get; set; } = new(ProtectionState.Active, "spy", null) { Claim = "none" };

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
