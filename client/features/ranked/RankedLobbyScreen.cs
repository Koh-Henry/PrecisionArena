using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Sign-in, connection notices and standings share the same application-owned attempt.</summary>
public partial class RankedLobbyScreen : Control
{
    private SceneRouter _router = null!;
    private RankedCoordinator _app = null!;
    private readonly PanelContainer _signIn = new() { ThemeTypeVariation = NeonTheme.GlowPanel };
    private readonly Label _title = Ui.Text("", NeonTheme.HeadingLabel);
    private readonly Label _detail = Ui.Text("", NeonTheme.MutedLabel);
    private readonly Label _persona = Ui.Text("");
    private readonly Label _ping = Ui.Text("", NeonTheme.MutedLabel);
    private readonly Label _score = Ui.Text("", NeonTheme.TimerLabel);
    private readonly Label _rank = Ui.Text("", NeonTheme.HeadingLabel);
    private readonly Label _hint = Ui.Text("", NeonTheme.MutedLabel);
    private readonly Label _notice = Ui.Text("", NeonTheme.MutedLabel);
    private readonly StandingsTable _table = new();
    private Button _retry = null!;
    private Button _play = null!;

    public HBoxContainer Content { get; } = new();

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
        centre.AddChild(_signIn);
        BuildSignIn();
        centre.AddChild(Content);
        Content.AddThemeConstantOverride("separation", 48);
        Content.AddChild(Profile());
        Content.AddChild(_table);
        _table.Selected += _app.Select;
        _table.RefreshRequested += _app.Refresh;
        _app.Changed += Apply;
        Apply();
    }

    private void BuildSignIn()
    {
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 29);
        _signIn.AddChild(content);
        _title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _title.CustomMinimumSize = new Vector2(960, 0);
        content.AddChild(_title);
        content.AddChild(_detail);
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        actions.AddThemeConstantOverride("separation", 17);
        content.AddChild(actions);
        _retry = Ui.Primary("Retry", _app.Open);
        actions.AddChild(_retry);
        actions.AddChild(Ui.Button("Main menu", Leave));
    }

    private VBoxContainer Profile()
    {
        var profile = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0), Alignment = BoxContainer.AlignmentMode.Center };
        profile.AddThemeConstantOverride("separation", 29);
        var heading = new VBoxContainer();
        heading.AddChild(Ui.Text("Ranked", NeonTheme.HeadingLabel));
        heading.AddChild(Ui.Text("CHAOS", NeonTheme.SectionLabel));
        profile.AddChild(heading);
        var identity = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        identity.AddThemeConstantOverride("separation", 24);
        _persona.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        _persona.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        identity.AddChild(_persona);
        identity.AddChild(_ping);
        profile.AddChild(identity);

        var stats = new HBoxContainer();
        stats.AddThemeConstantOverride("separation", 24);
        stats.AddChild(Stat("YOUR BEST", _score));
        stats.AddChild(Stat("GLOBAL RANK", _rank));
        profile.AddChild(stats);
        profile.AddChild(_hint);
        _notice.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        profile.AddChild(_notice);

        _play = Ui.Primary("Play Ranked Chaos", () => _app.Play());
        // Keep the Neon gradient and type at full size. The shorter inset fits the entire action in 520 units.
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
        {
            var box = (StyleBox)ThemeDB.GetDefaultTheme().GetStylebox(state, NeonTheme.PrimaryButton).Duplicate();
            box.ContentMarginLeft = box.ContentMarginRight = 29;
            _play.AddThemeStyleboxOverride(state, box);
        }
        profile.AddChild(_play);
        var back = Ui.Button("Main menu", Leave);
        back.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        profile.AddChild(back);
        return profile;
    }

    private static VBoxContainer Stat(string caption, Label value)
    {
        var stat = new VBoxContainer { CustomMinimumSize = new Vector2(248, 100) };
        stat.AddChild(Ui.Text(caption, NeonTheme.StatCaption));
        value.SizeFlagsVertical = SizeFlags.ExpandFill;
        value.VerticalAlignment = VerticalAlignment.Center;
        stat.AddChild(value);
        return stat;
    }

    private static void SetStat(Label value, string text, string style)
    {
        if (value.Text == text) return;
        value.Text = text;
        value.ThemeTypeVariation = style;
        if (value.GetCombinedMinimumSize().X > 248) value.ThemeTypeVariation = NeonTheme.StatValue;
        if (value.GetCombinedMinimumSize().X > 248) value.ThemeTypeVariation = "";
    }

    public override void _ExitTree()
    {
        _app.Changed -= Apply;
        _table.Selected -= _app.Select;
        _table.RefreshRequested -= _app.Refresh;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsActionPressed(InputActions.Menu)) return;

        // Play changes the coordinator before the deferred screen switch takes this handler out of the tree.
        if (_app.View == RankedView.Round)
        {
            GetViewport().SetInputAsHandled();
            _app.Interrupt(StopReason.Menu);
            return;
        }

        Leave();
    }

    private void Leave()
    {
        if (!Displays(_app.View)) return;

        GetViewport().SetInputAsHandled();
        _router.LeaveRanked(_app);
    }

    internal static bool Displays(RankedView view) => view is RankedView.SigningIn or RankedView.Lobby or RankedView.Problem;

    private void Apply()
    {
        _signIn.Visible = _app.View is RankedView.SigningIn or RankedView.Problem;
        Content.Visible = _app.View == RankedView.Lobby;
        if (_signIn.Visible)
        {
            RankedNotice? notice = _app.Notice;
            _title.Text = notice?.Title ?? "Signing in…";
            _detail.Visible = notice is not null;
            _detail.Text = notice?.Detail ?? "";
            _retry.Visible = notice?.Retry == true;
        }
        else if (Content.Visible)
        {
            RankedLobby lobby = _app.Lobby;
            _persona.Text = lobby.Name(lobby.SteamId);
            float width = _persona.GetThemeFont("font").GetStringSize(_persona.Text, fontSize: _persona.GetThemeFontSize("font_size")).X;
            _persona.CustomMinimumSize = new Vector2(Mathf.Min(width, 320), 0);
            _ping.Text = lobby.PingMs is int ping ? $"{ping} ms" : "—";
            SetStat(_score, lobby.Best is { } best ? DisplayFormat.Score(best.Score) : "—", NeonTheme.TimerLabel);
            SetStat(_rank, lobby.Best is { } entry ? $"#{entry.Rank}" : "—", NeonTheme.HeadingLabel);
            _hint.Text = lobby.Best is null ? "Complete a round to get ranked." : "";
            _notice.Visible = _app.Notice is not null;
            _notice.Text = _app.Notice is { } reason ? $"{reason.Title}\n{reason.Detail}" : "";
            _play.Disabled = !lobby.CanPlay;
            _table.Apply(lobby);
        }
    }
}
