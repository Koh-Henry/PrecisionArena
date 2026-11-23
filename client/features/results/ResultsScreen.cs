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

    /// <summary>The glowing panel that holds everything, centred on the screen.</summary>
    public PanelContainer Panel { get; private set; } = null!;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        Panel = new PanelContainer { ThemeTypeVariation = NeonTheme.GlowPanel };
        center.AddChild(Panel);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 21);
        Panel.AddChild(box);

        SessionResultDto r = Model.Result;
        int rate = Model.Rules.TickRate;
        bool completed = r.Terminal == SessionStates.Completed;
        Label heading = Ui.Text(completed ? "Round complete" : "Round aborted: " + DisplayFormat.AbortReason(r.AbortReason, Model.Record?.Summary.AbortDetail), NeonTheme.HeadingLabel);
        box.AddChild(heading);
        WrapWhenLong(heading);
        box.AddChild(Ui.Text(DisplayFormat.Score(r.Score), NeonTheme.ScoreLabel));
        box.AddChild(Ui.Text("SCORE", NeonTheme.StatCaption));

        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 29);
        grid.AddThemeConstantOverride("v_separation", 17);
        grid.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        box.AddChild(grid);
        AddStat(grid, string.Create(CultureInfo.InvariantCulture, $"{r.Hits}"), "Hits");
        AddStat(grid, string.Create(CultureInfo.InvariantCulture, $"{r.Misses}"), "Misses");
        AddStat(grid, string.Create(CultureInfo.InvariantCulture, $"{r.Expired}"), "Expired");
        AddStat(grid, DisplayFormat.Accuracy(r.AccuracyBasisPoints), "Accuracy");
        AddStat(grid, DisplayFormat.Milliseconds(r.MedianAcquisitionTicks, rate), "Median");
        AddStat(grid, DisplayFormat.MeanMilliseconds(r.MeanAcquisitionTicksX1000, rate), "Mean");

        bool newBest = Model.Record?.NewPersonalBest == true;
        Label badge = Ui.Text("NEW PERSONAL BEST", NeonTheme.BadgeLabel);
        badge.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        badge.Visible = newBest;
        box.AddChild(badge);

        RecordText = DisplayFormat.RecordLine(Model.Record);
        Label record = Ui.Text(RecordText, NeonTheme.MutedLabel);
        record.Visible = RecordText.Length > 0;
        box.AddChild(record);
        WrapWhenLong(record);
        box.AddChild(Ui.Text("Local Practice — unverified", NeonTheme.MutedLabel));

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 21);
        box.AddChild(buttons);
        RetryButton = Ui.Primary("Retry", () => _router.ShowPractice(Model.Request));
        MenuButton = Ui.Button("Menu", () => _router.ShowMenu());
        buttons.AddChild(RetryButton);
        buttons.AddChild(MenuButton);
    }

    /// <summary>Free text wraps at 900 units only when it is wider than that (measured with the theme font, so the label must already be in the tree); shorter text keeps the panel at its natural width.</summary>
    private static void WrapWhenLong(Label label)
    {
        const float MaxWidth = 900f;
        Font font = label.GetThemeFont("font");
        int size = label.GetThemeFontSize("font_size");
        if (font.GetStringSize(label.Text, HorizontalAlignment.Left, -1, size).X <= MaxWidth)
        {
            return;
        }

        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new Vector2(MaxWidth, 0);
    }

    private static void AddStat(GridContainer grid, string value, string caption)
    {
        var cell = new VBoxContainer { CustomMinimumSize = new Vector2(173, 0) };
        cell.AddChild(Ui.Text(value, NeonTheme.StatValue));
        cell.AddChild(Ui.Text(caption, NeonTheme.StatCaption));
        grid.AddChild(cell);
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
