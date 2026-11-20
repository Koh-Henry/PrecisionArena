using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

public sealed record ResultsModel(SessionResultDto Result, SessionStartRequest Request, PublicRulesetDto Rules, RecordOutcome? Record);

/// <summary>Shows one result DTO. Labelled as unverified local practice.</summary>
public partial class ResultsScreen : Control
{
    private SceneRouter _router = null!;

    public ResultsModel Model { get; private set; } = null!;

    public Button RetryButton { get; private set; } = null!;

    public Button MenuButton { get; private set; } = null!;

    public string RecordText { get; private set; } = string.Empty;

    public void Init(SceneRouter router, ResultsModel model)
    {
        _router = router;
        Model = model;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        center.AddChild(box);

        SessionResultDto r = Model.Result;
        int rate = Model.Rules.TickRate;
        string title = r.Terminal == SessionStates.Completed ? "Round complete" : "Round aborted: " + DisplayFormat.AbortReason(r.AbortReason, Model.Record?.Summary.AbortDetail);
        box.AddChild(Ui.Label(title, 48));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Score {r.Score}"), 40));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Hits {r.Hits}   Misses {r.Misses}   Expired {r.Expired}   Accuracy {DisplayFormat.Accuracy(r.AccuracyBasisPoints)}"), 28));
        box.AddChild(Ui.Label($"Median acquisition {DisplayFormat.Milliseconds(r.MedianAcquisitionTicks, rate)}   Mean {DisplayFormat.MeanMilliseconds(r.MeanAcquisitionTicksX1000, rate)}", 28));
        box.AddChild(Ui.Label("Local Practice — unverified", 20));
        RecordText = DisplayFormat.RecordLine(Model.Record);
        box.AddChild(Ui.Label(RecordText, 24));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 12);
        box.AddChild(buttons);
        RetryButton = Ui.Button("Retry", () => _router.ShowPractice(Model.Request));
        MenuButton = Ui.Button("Menu", () => _router.ShowMenu());
        buttons.AddChild(RetryButton);
        buttons.AddChild(MenuButton);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            _router.ShowMenu();
        }
    }
}
