using System;
using System.Collections.Generic;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public partial class MainMenu : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeMode _mode;
    private Label? _rulesLabel;

    public string? Message { get; private set; }

    /// <summary>One toggle per mode, in <see cref="PracticeModes.All"/> order.</summary>
    public IReadOnlyList<Button> ModeButtons { get; private set; } = Array.Empty<Button>();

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
        var buttons = new List<Button>();
        foreach (PracticeMode mode in PracticeModes.All)
        {
            PracticeMode captured = mode;
            Button button = Ui.Toggle(PracticeModes.MenuName(mode), group, () =>
            {
                _mode = captured;
                RefreshRulesLabel();
            });
            button.ButtonPressed = mode == _mode;
            buttons.Add(button);
            modes.AddChild(button);
        }

        ModeButtons = buttons;
        _rulesLabel = Ui.Label(string.Empty, 22);
        box.AddChild(_rulesLabel);
        RefreshRulesLabel();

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

    /// <summary>Shows the custom-practice line for the selected mode, or nothing when the mode runs its preset rules.</summary>
    private void RefreshRulesLabel()
    {
        if (_rulesLabel is null)
        {
            return;
        }

        string? label = _services.Settings.CustomLabel(_mode);
        _rulesLabel.Text = label ?? string.Empty;
        _rulesLabel.Visible = label is not null;
    }
}
