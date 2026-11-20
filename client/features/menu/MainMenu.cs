using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public partial class MainMenu : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeMode _mode;

    public string? Message { get; private set; }

    public Button StaticButton { get; private set; } = null!;

    public Button MovingButton { get; private set; } = null!;

    public Button StartButton { get; private set; } = null!;

    public Button HistoryButton { get; private set; } = null!;

    public Button SettingsButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services, string? message)
    {
        _router = router;
        _services = services;
        Message = message;
    }

    public override void _Ready()
    {
        PracticeSettings settings = _services.Settings;
        _mode = settings.DefaultMode;
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 20);
        center.AddChild(box);

        box.AddChild(Ui.Label("Precision Arena", 64));
        var modes = new HBoxContainer();
        modes.AddThemeConstantOverride("separation", 12);
        box.AddChild(modes);
        var group = new ButtonGroup();
        StaticButton = Ui.Toggle("Static Click", group, () => _mode = PracticeMode.Static);
        MovingButton = Ui.Toggle("Moving Click", group, () => _mode = PracticeMode.Moving);
        (_mode == PracticeMode.Moving ? MovingButton : StaticButton).ButtonPressed = true;
        modes.AddChild(StaticButton);
        modes.AddChild(MovingButton);
        string rules = settings.IsCustom
            ? $"Custom practice: radius {settings.TargetRadius}, lifetime {DisplayFormat.Seconds(settings.LifetimeTicks, RulesetCatalog.TickRateFor(settings.DefaultMode))} s"
            : "Preset rules";
        box.AddChild(Ui.Label(rules, 22));

        StartButton = Ui.Button("Start", () => _router.ShowPractice(_services.Settings.ToStartRequest(_mode)));
        box.AddChild(StartButton);
        var more = new HBoxContainer();
        more.AddThemeConstantOverride("separation", 12);
        box.AddChild(more);
        HistoryButton = Ui.Button("History", () => _router.ShowHistory());
        SettingsButton = Ui.Button("Settings", () => _router.ShowSettings());
        more.AddChild(HistoryButton);
        more.AddChild(SettingsButton);
        more.AddChild(Ui.Button("Quit", () => GetTree().Quit()));
        if (Message is not null)
        {
            Label message = Ui.Label(Message, 22);
            message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            message.CustomMinimumSize = new Vector2(900, 0);
            box.AddChild(message);
        }
    }
}
