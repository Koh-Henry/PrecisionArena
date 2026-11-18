using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public partial class MainMenu : Control
{
    private SceneRouter _router = null!;
    private string? _message;
    private PracticeMode _mode = PracticeMode.Static;

    public Button StaticButton { get; private set; } = null!;

    public Button MovingButton { get; private set; } = null!;

    public Button StartButton { get; private set; } = null!;

    public void Init(SceneRouter router, string? message)
    {
        _router = router;
        _message = message;
    }

    public override void _Ready()
    {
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
        StaticButton.ButtonPressed = true;
        modes.AddChild(StaticButton);
        modes.AddChild(MovingButton);

        StartButton = Ui.Button("Start", () => _router.ShowPractice(PracticeRequests.For(_mode)));
        box.AddChild(StartButton);
        if (_message is not null)
        {
            box.AddChild(Ui.Label(_message, 24));
        }
    }
}
