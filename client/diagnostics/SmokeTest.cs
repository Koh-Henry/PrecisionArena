using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly ManualSessionClock _clock = new();
    private IEnumerator<bool>? _script;
    private Main _main = null!;
    private string _scenario = "setup";
    private int _frames;

    private SceneRouter Router => _main.Router;

    public override void _Ready()
    {
        ProcessPriority = -100;
        _main = GD.Load<PackedScene>("res://app/main.tscn").Instantiate<Main>();
        _main.ClockOverride = _clock;
        _main.EntropyOverride = new FixedSessionEntropy();
        AddChild(_main);
        _script = Script().GetEnumerator();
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
                GD.Print("SMOKE PASS");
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

    private IEnumerable<bool> Script()
    {
        foreach (bool step in Scenarios())
        {
            yield return step;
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
        Click(new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit));
        yield return true;
        Check(practice.LastOutcome?.Status == ShotStatuses.Hit, $"centre click was {practice.LastOutcome?.Status ?? "unresolved"}");
        Check(practice.Hud.ScoreText == "Score 100", $"HUD shows '{practice.Hud.ScoreText}'");
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        CompletedRound round = _main.Services.LastRound!;
        Check(results.Model.Result == round.Result, "results screen differs from the session result");
        Check(results.Model.Result.Terminal == SessionStates.Completed && results.Model.Result.Score == 100, "unexpected static result");
        Check(round.SelfCheck.Passed, "replay self-check failed");

        // S2: moving round completes.
        _scenario = "S2";
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.MovingButton));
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

        foreach (bool s in RestartAtTheDeadline())
        {
            yield return s;
        }
    }

    /// <summary>S10: R pressed after the deadline but before the pump that would finish the round shows the completed result instead of discarding it.</summary>
    private IEnumerable<bool> RestartAtTheDeadline()
    {
        _scenario = "S10";
        int endedBefore = _main.Services.RoundsEnded;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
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

        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "the deadline round was not shown as completed");
        Check(_main.Services.RoundsEnded - endedBefore == 1, $"expected one result, saw {_main.Services.RoundsEnded - endedBefore}");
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
}
