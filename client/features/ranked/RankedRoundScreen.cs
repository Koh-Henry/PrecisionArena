using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>A borrowed ranked session. Main pumps it and resolves the frame before this view presents it.</summary>
public partial class RankedRoundScreen : Node
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private RankedCoordinator _app = null!;
    private RankedRoundFlow _round = null!;
    private PublicRulesetDto _rules = null!;
    private readonly FeedbackAudio _audio = new();
    private readonly CenterContainer _overlay = new() { Visible = false };
    private readonly Label _message = Ui.Text("", NeonTheme.HeadingLabel);
    private Button _menu = null!;
    private string? _status;
    private int? _countdown;
    private bool _started;
    private bool? _savedAccumulation;

    public ArenaView Arena { get; } = new();
    public Hud Hud { get; } = new();
    public PracticePointer Pointer { get; } = new();
    public InputRouter Router { get; } = new();

    public void Init(SceneRouter router, AppServices services, RankedCoordinator app)
    {
        _router = router;
        _services = services;
        _app = app;
        _round = app.Round;
        _rules = RulesetCatalog.Describe(_round.Request) ?? throw new InvalidOperationException("Invalid ranked rules.");
    }

    public override void _Ready()
    {
        AddChild(Arena);
        AddChild(_audio);
        var hudLayer = new CanvasLayer { Layer = 1 };
        AddChild(hudLayer);
        hudLayer.AddChild(Hud);
        hudLayer.AddChild(_overlay);
        _overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 29);
        _overlay.AddChild(column);
        column.AddChild(_message);
        _menu = Ui.Button("Menu", Leave);
        _menu.SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter;
        column.AddChild(_menu);

        var pointerLayer = new CanvasLayer { Layer = 2 };
        AddChild(pointerLayer);
        Pointer.Init(_services.Settings, _services.Clock, Arena, tap: null, captureOnReady: false);
        pointerLayer.AddChild(Pointer);
        RoundDiagnostics? timing = null;
#if PA_COST
        if (CostStudy.Ranked && _services.Diagnostics is { Level: DiagnosticsLevel.Timing } study)
        {
            timing = study;
            _round.Session.StateChanged += study.OnSnapshot;
            var frames = new FrameProbe();
            frames.Init(study, _services.Clock);
            AddChild(frames);
        }
#endif
        Router.Init(_round.Session, _services.Clock, Arena, Pointer, Presented, timing);
        AddChild(Router);
        _round.Session.ShotResolved += OnShotResolved;
        Present();
    }

    public override void _ExitTree()
    {
        _round.Session.ShotResolved -= OnShotResolved;
#if PA_COST
        if (CostStudy.Ranked && _services.Diagnostics is { } timing) _round.Session.StateChanged -= timing.OnSnapshot;
#endif
        ReleaseAim();
    }

    internal void Interrupt(StopReason reason)
    {
        if (_app.View != RankedView.Round) return;

        ReleaseAim();
        _app.Interrupt(reason);
        if (_app.View == RankedView.Closed) _router.LeaveRanked(_app);
    }

    private void Leave()
    {
        if (_app.View == RankedView.Round && (_round.Waiting || _round.Stopping))
            _router.LeaveRanked(_app);
    }

    private SessionSnapshot? Presented() =>
        _app.View == RankedView.Round && Pointer.Captured && _round.CanShoot ? _round.Presented : null;

    public override void _Process(double delta) => Present();

    private void Present()
    {
        if (_app.View != RankedView.Round || _app.RequiresReconnect)
        {
            ReleaseAim();
            Hud.Visible = _overlay.Visible = false;
            return;
        }

        // Both the countdown and ping can change without another snapshot. A restart reuses this screen.
        SessionSnapshot? snapshot = _round.Presented;
        string? status = _round.Waiting ? "Waiting for the official result"
            : _round.Stopping ? "Stopping round…"
            : snapshot is null || _round.Phase == SessionPhase.Preparing ? "Preparing round…"
            : null;
        if (_status != status)
        {
            _status = status;
            _overlay.Visible = status is not null;
            _message.Text = status ?? "";
            _menu.Visible = _round.Waiting || _round.Stopping;
            Hud.Visible = status is null;
            if (status is not null)
            {
                Arena.Feedback.Clear();
                _countdown = null;
                if (!_round.Waiting) _started = false;
            }
        }

        if (status is not null || snapshot is null || _round.Interrupted)
        {
            ReleaseAim();
            return;
        }

        int? countdown = _round.CountdownSeconds;
        Hud.ApplyRanked(snapshot, _rules, countdown, _app.Lobby.PingMs);
        if (_countdown != countdown)
        {
            _countdown = countdown;
            if (countdown.HasValue) _audio.Tick();
        }

        // Aim through a predicted hit. Only a visible server target enables shots or resumes aim after waiting.
        if (_round.Phase == SessionPhase.Countdown) Pointer.Capture();
        if (!_round.CanShoot)
        {
            Arena.Target.Apply(null);
            return;
        }

        Pointer.Capture();
        if (_savedAccumulation is null && _services.Options.Accumulation == InputAccumulation.OffDuringRounds)
        {
            _savedAccumulation = Input.UseAccumulatedInput;
            Input.UseAccumulatedInput = false;
        }

        if (!_started)
        {
            _started = true;
            _audio.Go();
        }

        Arena.Target.Apply(snapshot.Targets[0]);
    }

    private void ReleaseAim()
    {
        Pointer.Release();
        Arena.Target.Apply(null);
        if (_savedAccumulation is { } saved)
        {
            Input.UseAccumulatedInput = saved;
            _savedAccumulation = null;
        }
    }

    private void OnShotResolved(ShotOutcomeDto outcome)
    {
#if PA_COST
        if (CostStudy.Ranked) _services.Diagnostics?.Shots.OnResolved(outcome, _services.Clock.NowMicroseconds);
#endif
        if (outcome.RoundId != _round.Presented?.RoundId || _round.Stopping) return;

        Arena.Feedback.Resolve(outcome.Sequence, outcome.Status);
        if (outcome.Status == ShotStatuses.Hit) _audio.Hit();
        if (outcome.Status == ShotStatuses.Miss) _audio.Miss();
    }
}
