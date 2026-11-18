using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Live HUD. Every control ignores the mouse, so clicks reach the input router; values are display-only.</summary>
public partial class Hud : Control
{
    private Label _time = null!;
    private Label _score = null!;
    private Label _counts = null!;
    private Label _accuracy = null!;
    private Label _countdown = null!;

    public string ScoreText => _score.Text;

    public string CountdownText => _countdown.Visible ? _countdown.Text : string.Empty;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(Ui.Label("PRACTICE", 28, new Vector2(24, 28)));
        _time = Add(Ui.Label("60.00", 40, new Vector2(900, 20)));
        _score = Add(Ui.Label("Score 0", 28, new Vector2(1180, 28)));
        _accuracy = Add(Ui.Label("0.00%", 28, new Vector2(1420, 28)));
        _counts = Add(Ui.Label("Hits 0  Misses 0", 28, new Vector2(1600, 28)));
        _countdown = Add(Ui.Label(string.Empty, 160, new Vector2(900, 420)));
    }

    public void Apply(SessionSnapshot snapshot, PublicRulesetDto rules)
    {
        HudStats stats = HudStats.From(snapshot, rules);
        _time.Text = DisplayFormat.Seconds(stats.RemainingTicks, rules.TickRate);
        _score.Text = string.Create(CultureInfo.InvariantCulture, $"Score {stats.Score}");
        _accuracy.Text = DisplayFormat.Accuracy(stats.AccuracyBasisPoints);
        _counts.Text = string.Create(CultureInfo.InvariantCulture, $"Hits {snapshot.Hits}  Misses {snapshot.Misses}");
        _countdown.Visible = stats.CountdownSeconds is not null;
        _countdown.Text = stats.CountdownSeconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private Label Add(Label label)
    {
        AddChild(label);
        return label;
    }
}
