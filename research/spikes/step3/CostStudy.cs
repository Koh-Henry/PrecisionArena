using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

// Compiled only into internal Cost copies. Synthetic clicks enter this game's viewport, never the desktop.
internal static class CostStudy
{
    private static readonly string? Run = System.Environment.GetEnvironmentVariable("PA_COST_RUN");
    private static readonly Dictionary<(string Stage, ulong Frame), long> Work = new();
    private static long _initialized, _completed, _menu, _ready, _running;
    private static int _finished;
    private static bool _started, _clicked, _stopped;

    public static bool Ranked => Run is "channel" or "wss";

    internal readonly struct Timing(string stage, long start) : IDisposable
    {
        public void Dispose()
        {
            long ticks = Stopwatch.GetElapsedTime(start).Ticks;
            var key = (stage, Engine.GetProcessFrames());
            Work[key] = Work.GetValueOrDefault(key) + ticks;
        }
    }

    public static Timing Measure(string stage)
    {
        long start = Stopwatch.GetTimestamp();
        if (stage == "init") _initialized = start;
        return new Timing(stage, start);
    }

    public static void Track(IProtectionSession session)
    {
        if (session is PackageSession signed)
            _ = signed.Completion.ContinueWith(_ => Interlocked.Exchange(ref _completed, Stopwatch.GetTimestamp()),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public static void Frame(Main main)
    {
        if (string.IsNullOrEmpty(Run) || _stopped) return;
        try { Advance(main); }
        catch (Exception error)
        {
            GD.Print("STUDY ERROR " + error.GetType().Name);
            _stopped = true;
            main.Router.Quit();
        }
    }

    private static void Advance(Main main)
    {
        var services = main.Services;
        long now = services.Clock.NowMicroseconds;
        var screen = main.Router.Current;
        if (_menu == 0)
        {
            if (screen is not MainMenu || !services.StartupMs.HasValue) return;
            _menu = now;
            _ready = now + 2_000_000;
        }
        if (now < _ready) return;
        if (!_started && _finished == 0)
        {
            if (services.Protection.Status.Claim == "checking") return;
            using var process = Process.GetCurrentProcess();
            long complete = Interlocked.Read(ref _completed);
            long checkUs = complete == 0 ? -1 : Stopwatch.GetElapsedTime(_initialized, complete).Ticks / 10;
            GD.Print($"STUDY START {services.StartupMs} {checkUs} {process.WorkingSet64} {process.PeakWorkingSet64} {services.Protection.Status.Claim}");
            if (Run == "startup") { Stop(main); return; }
            if (services.Diagnostics is null || (Ranked && services.Options.Diagnostics != DiagnosticsLevel.Timing))
                throw new InvalidOperationException();
            if (Ranked)
            {
                _started = true;
                main.Router.OpenRanked();
                return;
            }
        }

        if (Ranked)
        {
            var app = main.Ranked;
            if (app.View == RankedView.Problem || app.View == RankedView.Closed) throw new InvalidOperationException();
            if (app.View == RankedView.Lobby && app.Lobby.CanPlay)
            {
                if (!app.Play()) throw new InvalidOperationException();
                _started = true;
            }
            else if (app.View == RankedView.Official && screen is RankedResultScreen && _started)
            {
                var time = DateTimeOffset.UtcNow;
                var report = services.Diagnostics!.BuildRankedTiming(app.Official!.Result, time);
                if (new DiagnosticsArchive(new PhysicalFileStore(), services.DataDirectory).Save(report, time).Error is not null)
                    throw new InvalidOperationException();
                Complete(main, report.Terminal, now);
            }
            else if (!_started && app.View == RankedView.Official)
            {
                if (!app.Play()) throw new InvalidOperationException();
                _started = true;
            }
            if (app.View == RankedView.Round && app.Round.CanShoot && screen is RankedRoundScreen r && r.Pointer.Captured)
                ClickOnce(main, now);
        }
        else if (!_started)
        {
            var mode = Run == "B1" && _finished < 6 ? PracticeMode.Static : PracticeMode.Moving;
            main.Router.ShowPractice(services.Settings.ToStartRequest(mode));
            _started = true;
        }
        else if (screen is PracticeScreen { LastSnapshot.State: SessionStates.Running, Pointer.Captured: true })
            ClickOnce(main, now);
        else if (screen is ResultsScreen results)
            Complete(main, results.Model.Result.Terminal, now);
    }

    private static void ClickOnce(Main main, long now)
    {
        if (_running == 0) _running = now;
        if (_clicked || now - _running < 10_000_000) return;
        _clicked = true;
        var viewport = main.GetViewport();
        var point = viewport.GetVisibleRect().GetCenter();
        foreach (bool pressed in new[] { true, false })
            viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed,
                Position = point, GlobalPosition = point }, true);
    }

    private static void Complete(Main main, string terminal, long now)
    {
        if (terminal != SessionStates.Completed || !_clicked) throw new InvalidOperationException();
        _finished++;
        GD.Print($"STUDY ROUND {_finished}");
        int count = Run switch { "B1" => 11, "single" => 1, "channel" or "wss" => 3, _ => 4 };
        if (_finished == count) { Stop(main); return; }
        _started = _clicked = false;
        _running = 0;
        _ready = now + 750_000;
    }

    private static void Stop(Main main)
    {
        _stopped = true;
        main.Router.Quit();
    }

    // CloseForExitAsync has already freed Main and run its NotificationPredelete cleanup.
    public static void Finish()
    {
        if (string.IsNullOrEmpty(Run)) return;
        foreach (var item in Work)
            GD.Print($"STUDY WORK {item.Key.Stage} {item.Key.Frame} {item.Value}");
        GD.Print($"STUDY DONE {_finished}");
    }
}
