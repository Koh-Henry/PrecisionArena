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
    private int? _lastCountdown;

    public ISessionClient Session { get; private set; } = null!;

    public InputRouter Router { get; private set; } = null!;

    public Hud Hud { get; private set; } = null!;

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
        _audio = new FeedbackAudio();
        AddChild(_audio);

        Session = _services.CreateSession();
        Session.StateChanged += OnStateChanged;
        Session.ShotResolved += OnShotResolved;
        Session.Completed += OnCompleted;
        Session.Failed += OnFailed;
        var controller = new SessionController();
        controller.Init(Session);
        AddChild(controller);
        Router = new InputRouter();
        Router.Init(Session, _services.Clock, _arena, () => LastSnapshot);
        AddChild(Router);
        Session.Start(_request);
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
            StopQuietly(StopReason.Menu);
            _router.ShowMenu();
        }
    }

    private void Restart()
    {
        StopQuietly(StopReason.Restart);
        Session.Start(_request);
    }

    /// <summary>Stops without routing to results: the caller decides where to go next.</summary>
    private void StopQuietly(StopReason reason)
    {
        _suppressRouting = true;
        try
        {
            Session.Stop(reason);
        }
        finally
        {
            _suppressRouting = false;
        }
    }

    private void OnStateChanged(SessionSnapshot snapshot)
    {
        if (snapshot.RoundId != RoundId)
        {
            _arena.Feedback.Clear();
            ResolvedShots = 0;
        }

        LastSnapshot = snapshot;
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
        if (_suppressRouting || result.RoundId != RoundId)
        {
            return;
        }

        _router.ShowResults(new ResultsModel(result, _request, _rules));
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
    }
}
