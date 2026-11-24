using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>One practice screen: owns the session controller, input router and views. Presents DTOs only.</summary>
public partial class PracticeScreen : Node
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private SessionStartRequest _request = null!;
    private PublicRulesetDto _rules = null!;
    private ArenaView _arena = null!;
    private FeedbackAudio _audio = null!;
    private bool _suppressRouting;
    private bool _routed;
    private SessionResultDto? _suppressedResult;
    private int? _lastCountdown;
    private RoundDiagnostics? _diagnostics;
    private bool? _savedAccumulation;

    public ISessionClient Session { get; private set; } = null!;

    public InputRouter Router { get; private set; } = null!;

    public PracticePointer Pointer { get; private set; } = null!;

    public Hud Hud { get; private set; } = null!;

    public ArenaView Arena => _arena;

    public SessionSnapshot? LastSnapshot { get; private set; }

    public ShotOutcomeDto? LastOutcome { get; private set; }

    public int ResolvedShots { get; private set; }

    public long RoundId => LastSnapshot?.RoundId ?? LocalPracticeSession.NoRound;

    public bool IsRoundActive => LastSnapshot is null || LastSnapshot.State is SessionStates.Countdown or SessionStates.Running;

    public void Init(SceneRouter router, AppServices services, SessionStartRequest request)
    {
        _router = router;
        _services = services;
        _request = request;
    }

    public override void _Ready()
    {
        _rules = RulesetCatalog.Describe(_request) ?? throw new InvalidOperationException("The practice request is invalid.");
        _arena = new ArenaView();
        AddChild(_arena);
        var hudLayer = new CanvasLayer { Layer = 1 };
        AddChild(hudLayer);
        Hud = new Hud();
        hudLayer.AddChild(Hud);
        Hud.SetMode(DisplayFormat.Configuration(_request));
        _audio = new FeedbackAudio();
        AddChild(_audio);

        Session = _services.CreateSession();
        Session.StateChanged += OnStateChanged;
        Session.ShotResolved += OnShotResolved;
        Session.Completed += OnCompleted;
        Session.Failed += OnFailed;
        _diagnostics = _services.Diagnostics;
        var controller = new SessionController();
        controller.Init(Session, _diagnostics);
        AddChild(controller);
        InputEvidenceTap? tap = _diagnostics is { Level: DiagnosticsLevel.Samples } samples ? new InputEvidenceTap(samples, () => LastSnapshot) : null;
        var pointerLayer = new CanvasLayer { Layer = 2 };
        AddChild(pointerLayer);
        Pointer = new PracticePointer();
        Pointer.Init(_services.Settings, _services.Clock, _arena, tap);
        pointerLayer.AddChild(Pointer);
        Router = new InputRouter();
        Router.Init(Session, _services.Clock, _arena, Pointer, () => LastSnapshot, _diagnostics);
        AddChild(Router);
        if (_diagnostics is not null)
        {
            var frames = new FrameProbe();
            frames.Init(_diagnostics, _services.Clock);
            AddChild(frames);
        }

        GetTree().Root.SizeChanged += OnSizeChanged;
        Session.Start(_request);
    }

    public override void _ExitTree()
    {
        GetTree().Root.SizeChanged -= OnSizeChanged;
        Pointer?.Release();
        RestoreAccumulation();
    }

    /// <summary>Called by Main on application or window focus loss.</summary>
    public void OnFocusLost()
    {
        Pointer.Release();
        Interrupt(StopReason.FocusLoss);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Restart))
        {
            GetViewport().SetInputAsHandled();
            Restart();
        }
        else if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            if (StopQuietly(StopReason.Menu) is { } completed)
            {
                ShowResults(completed);
            }
            else
            {
                ShowMenu();
            }
        }
    }

    private void Restart()
    {
        if (StopQuietly(StopReason.Restart) is { } completed)
        {
            ShowResults(completed);
            return;
        }

        Session.Start(_request);
    }

    private void OnSizeChanged()
    {
        Pointer.Release();
        Interrupt(StopReason.DisplayChange);
    }

    /// <summary>Focus loss or a display change: a running round goes to results; a countdown has no result, so return to the menu.</summary>
    private void Interrupt(StopReason reason)
    {
        if (!IsRoundActive)
        {
            return;
        }

        Session.Stop(reason);
        if (!_routed)
        {
            string why = reason == StopReason.FocusLoss ? DisplayFormat.AbortReason("focusLoss") : DisplayFormat.AbortReason(null, SessionErrorCodes.DisplayChanged);
            ShowMenu("Round cancelled: " + why + ".");
        }
    }

    /// <summary>
    /// Stops without routing to results: the caller decides where to go next. Returns the result when the stop's
    /// final running step reached the deadline, so a round that completed anyway is shown rather than discarded.
    /// </summary>
    private SessionResultDto? StopQuietly(StopReason reason)
    {
        _suppressRouting = true;
        _suppressedResult = null;
        try
        {
            Session.Stop(reason);
        }
        finally
        {
            _suppressRouting = false;
        }

        return _suppressedResult is { Terminal: SessionStates.Completed } completed ? completed : null;
    }

    private void ShowResults(SessionResultDto result)
    {
        // The router attaches the saved record when it builds the screen, after the deferred record has run.
        _router.ShowResults(new ResultsModel(result, _request, _rules, null));
        _routed = true;
    }

    private void ShowMenu(string? message = null)
    {
        _router.ShowMenu(message);
        _routed = true;
    }

    /// <summary>Runs after the frame's events: a failure that ended the round without a result would otherwise leave a dead screen.</summary>
    private void LeaveIfStranded(SessionError error)
    {
        // A null snapshot here means the start itself failed, so no round is coming.
        if (!IsInstanceValid(this) || !IsInsideTree() || _routed || LastSnapshot is { State: SessionStates.Countdown or SessionStates.Running })
        {
            return;
        }

        ShowMenu($"Round stopped ({error.Code}): {error.Message}");
    }

    private void OnStateChanged(SessionSnapshot snapshot)
    {
        if (snapshot.RoundId != RoundId)
        {
            _arena.Feedback.Clear();
            ResolvedShots = 0;
        }

        LastSnapshot = snapshot;
        if (snapshot.State == SessionStates.Running)
        {
            SuspendAccumulation();
        }
        else if (snapshot.State is SessionStates.Completed or SessionStates.Aborted)
        {
            RestoreAccumulation();
        }

        _arena.Target.Apply(snapshot.Targets.Count > 0 ? snapshot.Targets[0] : null);
        Hud.Apply(snapshot, _rules);

        int? countdown = HudStats.From(snapshot, _rules).CountdownSeconds;
        if (countdown != _lastCountdown)
        {
            if (countdown is not null)
            {
                _audio.Tick();
            }
            else if (snapshot.State == SessionStates.Running)
            {
                _audio.Go();
            }

            _lastCountdown = countdown;
        }
    }

    private void OnShotResolved(ShotOutcomeDto outcome)
    {
        if (outcome.RoundId != RoundId)
        {
            return;
        }

        ResolvedShots++;
        LastOutcome = outcome;
        _diagnostics?.Shots.OnResolved(outcome, _services.Clock.NowMicroseconds);
        _arena.Feedback.Resolve(outcome.Sequence, outcome.Status);
        if (outcome.Status == ShotStatuses.Hit)
        {
            _audio.Hit();
        }
        else if (outcome.Status == ShotStatuses.Miss)
        {
            _audio.Miss();
        }
    }

    private void OnCompleted(SessionResultDto result)
    {
        if (result.RoundId != RoundId)
        {
            return;
        }

        if (_suppressRouting)
        {
            _suppressedResult = result;
            return;
        }

        ShowResults(result);
    }

    /// <summary><c>--input-accumulation=off-during-rounds</c>: Godot merges no mouse motion while a round runs.</summary>
    private void SuspendAccumulation()
    {
        if (_services.Options.Accumulation != InputAccumulation.OffDuringRounds || _savedAccumulation is not null)
        {
            return;
        }

        _savedAccumulation = Input.UseAccumulatedInput;
        Input.UseAccumulatedInput = false;
    }

    private void RestoreAccumulation()
    {
        if (_savedAccumulation is { } saved)
        {
            Input.UseAccumulatedInput = saved;
            _savedAccumulation = null;
        }
    }

    private void OnFailed(SessionError error)
    {
        if (error.Code == SessionErrorCodes.InternalError)
        {
            GD.PushError($"Session error: {error.Code}: {error.Message}");
        }
        else
        {
            GD.PushWarning($"Session error: {error.Code}: {error.Message}");
        }

        Callable.From(() => LeaveIfStranded(error)).CallDeferred();
    }
}
