using System;
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Live HUD: the 96-unit strip (title and mode on the left, the timer exactly centred, four stats on the right), a shrinking time bar
/// on the strip's bottom edge and the 3-2-1 countdown on the screen centre. Every control ignores the mouse, so clicks reach the input router.
/// </summary>
public partial class Hud : Control
{
    private const int BarHeight = 6;
    private readonly int[] _shown = { -1, -1, -1, -1 };
    private Label _title = null!;
    private Label _mode = null!;
    private Label _score = null!;
    private Label _accuracy = null!;
    private Label _hits = null!;
    private Label _misses = null!;
    private Label _countdownCaption = null!;
    private int _shownRemaining = -1;
    private int _shownCountdown = -1;
    private bool _ranked;
    private int? _shownPing;

    public PanelContainer Strip { get; private set; } = null!;

    /// <summary>The left group (title and mode line).</summary>
    public Control Left { get; private set; } = null!;

    /// <summary>The right-hand group of four stats.</summary>
    public Control Stats { get; private set; } = null!;

    public Label Timer { get; private set; } = null!;

    public Label CountdownLabel { get; private set; } = null!;

    /// <summary>The cyan-to-magenta bar on the strip's bottom edge; its width is the remaining fraction of the screen width.</summary>
    public Control TimeBar { get; private set; } = null!;

    /// <summary>The displayed score value, e.g. "2,400".</summary>
    public string ScoreText => _score.Text;

    public string CountdownText => CountdownLabel.IsVisibleInTree() ? CountdownLabel.Text : string.Empty;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;

        Strip = new PanelContainer { ThemeTypeVariation = NeonTheme.StripPanel, MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(0, ArenaLayout.HudHeight) };
        AddChild(Strip);
        Strip.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        Strip.OffsetBottom = ArenaLayout.HudHeight;

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        Strip.AddChild(row);

        // Left and right take equal shares of the width and the centre only as much as it needs, so the timer sits on x = 960.
        var left = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f, Alignment = BoxContainer.AlignmentMode.Center };
        row.AddChild(left);
        Left = left;
        _title = Aligned(Ui.Text("PRACTICE", NeonTheme.StripTitle), HorizontalAlignment.Left);
        left.AddChild(_title);
        _mode = Aligned(Ui.Text(string.Empty, NeonTheme.MutedLabel), HorizontalAlignment.Left);
        left.AddChild(_mode);

        Timer = Ui.Text("60.00", NeonTheme.TimerLabel);
        Timer.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        row.AddChild(Timer);

        var stats = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f, Alignment = BoxContainer.AlignmentMode.End };
        stats.AddThemeConstantOverride("separation", 38);
        row.AddChild(stats);
        Stats = stats;
        _score = AddStat(stats, "0", "SCORE");
        _accuracy = AddStat(stats, "0.00%", "ACCURACY");
        _hits = AddStat(stats, "0", "HITS");
        _misses = AddStat(stats, "0", "MISSES");

        TimeBar = new TextureRect
        {
            Texture = BarTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore,
            Position = new Vector2(0, ArenaLayout.HudHeight - BarHeight),
            Size = new Vector2(ArenaLayout.Width, BarHeight),
        };
        AddChild(TimeBar);

        // The countdown digit is centred on the screen; the caption hangs just below it.
        var centre = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(centre);
        centre.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        CountdownLabel = Ui.Text(string.Empty, NeonTheme.CountdownLabel);
        CountdownLabel.Visible = false;
        centre.AddChild(CountdownLabel);
        _countdownCaption = Ui.Text("GET READY", NeonTheme.CountdownCaption);
        _countdownCaption.Visible = false;
        AddChild(_countdownCaption);
        _countdownCaption.AnchorLeft = 0;
        _countdownCaption.AnchorRight = 1;
        _countdownCaption.AnchorTop = 0.5f;
        _countdownCaption.AnchorBottom = 0.5f;
        float digitHalf = CountdownLabel.GetCombinedMinimumSize().Y / 2f;
        _countdownCaption.OffsetTop = digitHalf + 8;
        _countdownCaption.OffsetBottom = digitHalf + 8 + _countdownCaption.GetCombinedMinimumSize().Y;
    }

    public void SetMode(string text) => _mode.Text = text;

    public void Apply(SessionSnapshot snapshot, PublicRulesetDto rules) =>
        Render(snapshot, rules, HudStats.From(snapshot, rules));

    public void ApplyRanked(SessionSnapshot snapshot, PublicRulesetDto rules, int? countdownSeconds, int? pingMs)
    {
        if (!_ranked || _shownPing != pingMs)
        {
            _ranked = true;
            _shownPing = pingMs;
            _title.Text = "RANKED";
            _mode.Text = pingMs is int ping ? $"Chaos · {ping} ms" : "Chaos · —";
        }

        // Ranked countdown ticks stay at zero. Only the displayed digit comes from the receipt clock.
        Render(snapshot, rules, HudStats.From(snapshot, rules) with { CountdownSeconds = countdownSeconds });
    }

    private void Render(SessionSnapshot snapshot, PublicRulesetDto rules, HudStats stats)
    {
        if (stats.RemainingTicks != _shownRemaining)
        {
            _shownRemaining = stats.RemainingTicks;
            Timer.Text = DisplayFormat.Seconds(stats.RemainingTicks, rules.TickRate);
            TimeBar.Size = new Vector2((float)(stats.RemainingFraction * ArenaLayout.Width), BarHeight);
        }

        Show(0, _score, DisplayFormat.Score, stats.Score);
        Show(1, _accuracy, DisplayFormat.Accuracy, stats.AccuracyBasisPoints);
        Show(2, _hits, DisplayFormat.Score, snapshot.Hits);
        Show(3, _misses, DisplayFormat.Score, snapshot.Misses);

        int countdown = stats.CountdownSeconds ?? -1;
        if (countdown != _shownCountdown)
        {
            _shownCountdown = countdown;
            bool counting = countdown >= 0;
            CountdownLabel.Visible = counting;
            _countdownCaption.Visible = counting;
            CountdownLabel.Text = counting ? countdown.ToString(CultureInfo.InvariantCulture) : string.Empty;
        }
    }

    /// <summary>Formats and sets a stat only when its number changed, so a steady round allocates nothing here.</summary>
    private void Show(int slot, Label label, Func<int, string> format, int value)
    {
        if (_shown[slot] == value)
        {
            return;
        }

        _shown[slot] = value;
        label.Text = format(value);
    }

    private static Label Aligned(Label label, HorizontalAlignment alignment)
    {
        label.HorizontalAlignment = alignment;
        return label;
    }

    private static Label AddStat(Container group, string value, string caption)
    {
        var pair = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        pair.AddThemeConstantOverride("separation", 0);
        Label valueLabel = Ui.Text(value, NeonTheme.StatValue);
        pair.AddChild(valueLabel);
        pair.AddChild(Ui.Text(caption, NeonTheme.StatCaption));
        group.AddChild(pair);
        return valueLabel;
    }

    private static GradientTexture2D BarTexture() => new()
    {
        Width = 256,
        Height = 2,
        Fill = GradientTexture2D.FillEnum.Linear,
        FillFrom = new Vector2(0, 0),
        FillTo = new Vector2(1, 0),
        Gradient = new Gradient { Offsets = new[] { 0f, 1f }, Colors = new[] { NeonPalette.Cyan, NeonPalette.Magenta } },
    };
}
