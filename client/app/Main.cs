using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Composition root. Keeps the M0/M2 probe (<c>--m0-smoke</c>), then builds services and shows the menu.</summary>
public partial class Main : Node
{
    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    private bool _startupPending;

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

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), LaunchOptions.M0SmokeArgument) >= 0)
        {
            GetTree().Quit(ok ? 0 : 1);
            return;
        }

        LaunchOptions options = LaunchOptionsOverride ?? LaunchOptions.Parse(OS.GetCmdlineUserArgs());
        foreach (string warning in options.Warnings)
        {
            GD.PushWarning("Launch argument ignored: " + warning);
        }

        // A Control only inherits a theme from a Control or Window parent, so the plain-Node Main breaks the chain from the root:
        // the screens' parent (a full-rect Control) carries the same theme instance.
        Theme theme = NeonTheme.Build();
        GetTree().Root.Theme = theme;
        GetNode<Control>("ScreenRoot").Theme = theme;
        AddChild(new Backdrop());
        MoveChild(GetChild(GetChildCount() - 1), 0);

        InputActions.EnsureRegistered();
        Services = new AppServices(
            ClockOverride ?? new MonotonicSessionClock(),
            EntropyOverride ?? new CryptoSessionEntropy(),
            DataDirectoryOverride ?? UserPaths.DataDirectory(),
            options,
            ProtectionOverride ?? new UnprotectedSession());
        GD.Print(Services.Protection.Status.ToLogLine());
        _startupPending = options.Diagnostics != DiagnosticsLevel.Off;
        AppServices.Apply(Services.Settings);
        Pointer = new MenuPointer(Services.CustomCursor) { Name = "MenuPointer" };
        AddChild(Pointer);
        Services.SettingsChanged += Pointer.Apply;
        GetTree().Root.SizeChanged += OnWindowResized;
        Pointer.Apply(Services.Settings);
        Router = new SceneRouter(GetNode<Node>("ScreenRoot"), Services);
        Router.ShowMenu(Services.StartupMessage);
    }

    private void OnWindowResized() => Pointer.Apply(Services.Settings);

    public override void _ExitTree()
    {
        if (Pointer is not null)
        {
            GetTree().Root.SizeChanged -= OnWindowResized;
        }
    }

    /// <summary>With diagnostics on: startup time from process start to the first frame that shows the menu.</summary>
    public override void _Process(double delta)
    {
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
        }
        else if (what == NotificationWMCloseRequest)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
        else if (what == NotificationPredelete)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            Services?.Protection.Dispose();
        }
    }

    /// <summary>F11 toggles fullscreen between rounds and is ignored during a countdown or round.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (Services is null || !@event.IsActionPressed(InputActions.ToggleFullscreen))
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (Router.Current is PracticeScreen { IsRoundActive: true })
        {
            return;
        }

        if (Services.UpdateSettings(Services.Settings with { Fullscreen = !Services.Settings.Fullscreen }) is { } error)
        {
            GD.PushWarning(error);
        }
    }
}
