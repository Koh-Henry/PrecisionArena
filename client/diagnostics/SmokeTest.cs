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

    private static IEnumerable<bool> Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return true;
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
}
