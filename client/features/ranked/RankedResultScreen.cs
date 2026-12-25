using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Only the coordinator's settled result can populate the score and standings.</summary>
public partial class RankedResultScreen : Control
{
    private SceneRouter _router = null!;
    private RankedCoordinator _app = null!;
    private Button _next = null!;
    private Button _board = null!;

    public Label Score { get; } = Ui.Text("", NeonTheme.ScoreLabel);
    public Label Badge { get; } = Ui.Text("NEW PERSONAL BEST", NeonTheme.BadgeLabel);
    public Label Rank { get; } = Ui.Text("", NeonTheme.StripTitle);

    internal static bool Displays(RankedCoordinator app) =>
        app.View == RankedView.Official ||
        app is { View: RankedView.Problem, Notice.ResultProblem: not RankedResultProblem.None };

    public void Init(SceneRouter router, RankedCoordinator app)
    {
        _router = router;
        _app = app;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var centre = new CenterContainer();
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(centre);
        var panel = new PanelContainer { ThemeTypeVariation = NeonTheme.GlowPanel };
        centre.AddChild(panel);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 21);
        panel.AddChild(column);

        RankedOfficial? official = _app.Official;
        if (official is not null)
        {
            column.AddChild(Ui.Text("Ranked — official", NeonTheme.StripTitle));
            column.AddChild(Ui.Text("Round complete", NeonTheme.HeadingLabel));
        }
        else
        {
            RankedNotice notice = _app.Notice!;
            column.AddChild(Ui.Text(notice.Title, NeonTheme.HeadingLabel));
            Label detail = Ui.Text(notice.Detail);
            detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            detail.CustomMinimumSize = new Vector2(680, 0);
            detail.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            column.AddChild(detail);
        }

        Score.Visible = official is not null;
        column.AddChild(Score);
        if (official is not null)
        {
            Score.Text = DisplayFormat.Score(official.Result.Score);
            column.AddChild(Ui.Text("SCORE", NeonTheme.StatCaption));
        }

        var standings = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        standings.AddThemeConstantOverride("separation", 29);
        Badge.Visible = official?.Settlement.NewBest == true;
        Rank.Visible = official?.Settlement.Rank is not null;
        if (official?.Settlement.Rank is int rank) Rank.Text = $"Global rank #{rank}";
        Rank.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        standings.AddChild(Badge);
        standings.AddChild(Rank);
        standings.Visible = Badge.Visible || Rank.Visible;
        column.AddChild(standings);
        if (official is not null) column.AddChild(Statistics(official));

        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        actions.AddThemeConstantOverride("separation", 21);
        column.AddChild(actions);
        _next = Ui.Primary("", Continue);
        _board = Ui.Button("Leaderboard", _app.ShowBoard);
        actions.AddChild(_next);
        actions.AddChild(_board);
        actions.AddChild(Ui.Button("Menu", () => _router.LeaveRanked(_app)));
        _app.Changed += ApplyActions;
        ApplyActions();
    }

    public override void _ExitTree() => _app.Changed -= ApplyActions;

    private void ApplyActions()
    {
        // A later disconnect keeps the delivered score in place. Reconnect is an explicit new sign-in.
        Visible = Displays(_app);
        if (!Visible) return;
        _board.Visible = _app.View == RankedView.Official && !_app.RequiresReconnect;
        _next.Text = _board.Visible ? "Play again"
            : _app.Notice?.ResultProblem == RankedResultProblem.SaveFailed ? "Back to Ranked"
            : "Reconnect";
    }

    private void Continue()
    {
        if (!Displays(_app)) return;
        if (_app.RequiresReconnect) _app.Open();
        else _app.Play();
    }

    private static GridContainer Statistics(RankedOfficial official)
    {
        var result = official.Result;
        int rate = RulesetCatalog.TickRateFor(PracticeMode.Chaos);
        var grid = new GridContainer { Columns = 3, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        grid.AddThemeConstantOverride("h_separation", 29);
        grid.AddThemeConstantOverride("v_separation", 17);
        void Stat(string value, string caption)
        {
            var cell = new VBoxContainer { CustomMinimumSize = new Vector2(173, 0) };
            cell.AddChild(Ui.Text(value, NeonTheme.StatValue));
            cell.AddChild(Ui.Text(caption, NeonTheme.StatCaption));
            grid.AddChild(cell);
        }

        Stat(result.Hits.ToString(CultureInfo.InvariantCulture), "Hits");
        Stat(result.Misses.ToString(CultureInfo.InvariantCulture), "Misses");
        Stat(result.Expired.ToString(CultureInfo.InvariantCulture), "Expired");
        Stat(DisplayFormat.Accuracy(result.AccuracyBasisPoints), "Accuracy");
        Stat(DisplayFormat.Milliseconds(result.MedianAcquisitionTicks, rate), "Median");
        Stat(DisplayFormat.MeanMilliseconds(result.MeanAcquisitionTicksX1000, rate), "Mean");
        return grid;
    }
}
