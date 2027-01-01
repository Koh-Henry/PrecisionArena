using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Composition root. Keeps the M0/M2 probe (<c>--m0-smoke</c>), then builds services and shows the menu.</summary>
public partial class Main : Node
{
    // Absent in development, ordinary release and AOT-only builds.
    static partial void ConfigurePackage(ref PackageTrust? package);

    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    private bool _startupPending;
    private bool _autoAcceptQuit;
    private bool _quitRequested;
    private Task? _rankedShutdown;

    [Signal]
    public delegate void ProbeCompletedEventHandler(string hash);

    [Export]
    public string ExpectedHash { get; set; } = PinnedStaticHash;

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionClock? ClockOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionEntropy? EntropyOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise the globalized <c>user://</c>.</summary>
    public string? DataDirectoryOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise parsed from the user arguments.</summary>
    public LaunchOptions? LaunchOptionsOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise <see cref="UnprotectedSession"/>.</summary>
    public IProtectionSession? ProtectionOverride { get; set; }

    /// <summary>Set by the offline smoke harness before the node enters the tree.</summary>
    public IRankedEnvironment? RankedEnvironmentOverride { get; set; }

    public RankedCoordinator Ranked { get; private set; } = null!;

    public AppServices Services { get; private set; } = null!;

    public SceneRouter Router { get; private set; } = null!;

    public MenuPointer Pointer { get; private set; } = null!;

    public override void _Ready()
    {
        var hash = RulesetHash.Compute(Ruleset.StaticClickV1);
        var ok = hash == ExpectedHash;
        ProbeCompleted += h => GD.Print($"M2 signal received: hash={h}");
        EmitSignal(SignalName.ProbeCompleted, hash);
        GD.Print($"M2 {(ok ? "OK" : "FAIL")}: ruleset hash={hash}, runtime={System.Environment.Version}, os={OS.GetName()}");

        LaunchOptions options = LaunchOptionsOverride ?? LaunchOptions.Parse(OS.GetCmdlineUserArgs());
        foreach (string warning in options.Warnings)
        {
            GD.PushWarning("Launch argument ignored: " + warning);
        }

        // The exported binding probe exits before creating services or touching player data.
        if (options.M0Smoke)
        {
            GetTree().Quit(ok ? 0 : 1);
            return;
        }

        PackageTrust? package = null;
        ConfigurePackage(ref package);
#if PA_REVIEW
        if (OS.HasFeature("headless") || DisplayServer.GetName() == "headless")
        {
            if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--review-table") >= 0)
            {
                GD.Print(ReviewTable.Collect(OS.GetExecutablePath().GetBaseDir(), package));
                GetTree().Quit();
                return;
            }
        }
#endif
        // Merged into the engine default theme, so Controls under a CanvasLayer or plain Node inherit it too.
        NeonTheme.Apply();
        AddChild(new Backdrop());
        MoveChild(GetChild(GetChildCount() - 1), 0);

        InputActions.EnsureRegistered();
        string dataDirectory = DataDirectoryOverride ?? UserPaths.DataDirectory();
        if (OS.HasEnvironment("PA_STARTUP_DATA_DIRECTORY"))
        {
            string expected = OS.GetEnvironment("PA_STARTUP_DATA_DIRECTORY");
            if (!Path.IsPathFullyQualified(expected) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)), StringComparison.OrdinalIgnoreCase))
            {
                GD.PushError("The startup profile does not match the isolated game data directory.");
                GetTree().Quit(1);
                return;
            }
        }

        Services = new AppServices(
            ClockOverride ?? new MonotonicSessionClock(),
            EntropyOverride ?? new CryptoSessionEntropy(),
            dataDirectory,
            options,
            ProtectionOverride ?? (package is null
                ? new UnprotectedSession()
                : new PackageSession(OS.GetExecutablePath().GetBaseDir(), package)));
        ProtectionStatus protection = Services.Protection.Status;
        GD.Print(protection.ToLogLine());
        Ranked = new RankedCoordinator(RankedEnvironmentOverride ?? new GameRankedEnvironment(package),
            Services.Clock, () =>
            {
#if PA_COST
                using var claim = CostStudy.Measure("signin");
#endif
                return Services.Protection.Status.Claim;
            });
        _startupPending = options.Diagnostics != DiagnosticsLevel.Off;
        AppServices.Apply(Services.Settings);
        Pointer = new MenuPointer(Services.CustomCursor) { Name = "MenuPointer" };
        AddChild(Pointer);
        Services.SettingsChanged += Pointer.Apply;
        _autoAcceptQuit = GetTree().AutoAcceptQuit;
        GetTree().AutoAcceptQuit = false;
        GetTree().Root.SizeChanged += OnWindowResized;
        Pointer.Apply(Services.Settings);
        Router = new SceneRouter(GetNode<Node>("ScreenRoot"), Services, Ranked, RequestQuit);
        Router.ShowMenu(Services.StartupMessage);
    }

    private void OnWindowResized()
    {
        InterruptRanked(StopReason.DisplayChange);
        Pointer.Apply(Services.Settings);
    }

    // The coordinator starts preparing before the deferred arena node can receive events.
    private void InterruptRanked(StopReason reason)
    {
        if (Ranked?.View != RankedView.Round) return;
        if (Router.Current is RankedRoundScreen arena) arena.Interrupt(reason);
        else Ranked.Interrupt(reason);
    }

    /// <summary>Stop accepting attempts and wait for the worker to release the connection and Steam identity.</summary>
    public Task BeginRankedShutdown() => _rankedShutdown ??= Ranked?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    private async void RequestQuit()
    {
        if (_quitRequested)
        {
            return;
        }

        SceneTree tree = GetTree();
        if (await CloseForExitAsync())
        {
#if PA_COST
            CostStudy.Finish();
#endif
            tree.Quit();
        }
    }

    internal async Task<bool> CloseForExitAsync()
    {
        _quitRequested = true;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        try
        {
            await BeginRankedShutdown();
        }
        catch (Exception)
        {
            GD.PushWarning("Ranked cleanup failed during shutdown.");
        }

        if (!IsInstanceValid(this) || !IsInsideTree())
        {
            return false;
        }

        // The tree outlives Main. Let Godot finish freeing the scene before native shutdown.
        SceneTree tree = GetTree();
        QueueFree();
        while (IsInstanceValid(this))
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        return true;
    }

    public override void _ExitTree()
    {
        _ = BeginRankedShutdown();
        if (Pointer is not null)
        {
            GetTree().AutoAcceptQuit = _autoAcceptQuit;
            GetTree().Root.SizeChanged -= OnWindowResized;
            Services.SettingsChanged -= Pointer.Apply;
        }
    }

    public override void _Process(double delta)
    {
        if (Ranked is not null && _rankedShutdown is null)
        {
#if PA_COST
            long start = Services.Clock.NowMicroseconds;
#endif
            Ranked.Pump();
#if PA_COST
            if (CostStudy.Ranked) Services.Diagnostics?.OnPumped(Services.Clock.NowMicroseconds - start);
            CostStudy.Frame(this);
#endif
        }

        // Diagnostics measure startup up to the first frame that shows the menu.
        if (!_startupPending || Router?.Current is not MainMenu)
        {
            return;
        }

        _startupPending = false;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Services.StartupMs = (long)(DateTime.Now - process.StartTime).TotalMilliseconds;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            (Router?.Current as PracticeScreen)?.OnFocusLost();
            InterruptRanked(StopReason.FocusLoss);
        }
        else if (what == NotificationWMCloseRequest)
        {
            RequestQuit();
        }
        else if (what == NotificationPredelete)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
#if PA_COST
            using var timing = CostStudy.Measure("teardown");
#endif
            Services?.Protection.Dispose();
        }
    }

    /// <summary>F11 toggles fullscreen between rounds and is ignored during a countdown or round.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        // Escape belongs to the coordinator's current state, even between Play again and the deferred arena.
        if (Ranked is { View: not RankedView.Closed } && @event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            if (Ranked.View == RankedView.Round) InterruptRanked(StopReason.Menu);
            else Router.LeaveRanked();
            return;
        }

        if (Ranked?.View == RankedView.Round && @event.IsActionPressed(InputActions.Restart))
        {
            GetViewport().SetInputAsHandled();
            InterruptRanked(StopReason.Restart);
            return;
        }

        if (Services is null || !@event.IsActionPressed(InputActions.ToggleFullscreen))
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (Router.Current is PracticeScreen { IsRoundActive: true } || Ranked?.View == RankedView.Round)
        {
            return;
        }

        if (Services.UpdateSettings(Services.Settings with { Fullscreen = !Services.Settings.Fullscreen }) is { } error)
        {
            GD.PushWarning(error);
        }
    }
}
