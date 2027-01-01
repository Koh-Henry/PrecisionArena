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

    /// <summary>The centred column holding every control; the layout checks measure it.</summary>
    public Control Content { get; private set; } = null!;

    /// <summary>The wrapped startup message, or null when there is none.</summary>
    public Label? MessageLabel { get; private set; }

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
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 29);
        center.AddChild(box);
        Content = box;

        box.AddChild(TitleGradient.Create("Precision Arena"));
        var modes = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        modes.AddThemeConstantOverride("separation", 17);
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
        _rulesLabel = Ui.Text(string.Empty, NeonTheme.MutedLabel);
        box.AddChild(_rulesLabel);
        RefreshRulesLabel();

        var play = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        play.AddThemeConstantOverride("separation", 17);
        box.AddChild(play);
        StartButton = Ui.Primary("Start practice", () => _router.ShowPractice(_services.Settings.ToStartRequest(_mode)));
        play.AddChild(StartButton);
        Button ranked = Ui.Button("Ranked", _router.OpenRanked);
        play.AddChild(ranked);
        var more = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        more.AddThemeConstantOverride("separation", 17);
        box.AddChild(more);
        HistoryButton = Ui.Button("History", () => _router.ShowHistory());
        SettingsButton = Ui.Button("Settings", () => _router.ShowSettings());
        more.AddChild(HistoryButton);
        more.AddChild(SettingsButton);
        more.AddChild(Ui.Button("Quit", _router.Quit));
#if PA_COST
        using var menuTiming = CostStudy.Measure("menu");
#endif
        if (_services.Protection.Status.State == ProtectionState.Initializing)
        {
            var timer = new Timer { WaitTime = 0.1 };
            AddChild(timer);
            timer.Timeout += () =>
            {
#if PA_COST
                using var poll = CostStudy.Measure("menu");
#endif
                if (_services.Protection.Status.State == ProtectionState.Initializing) return;
                timer.Stop();
                if (!IsQueuedForDeletion()) ShowPackageStatus();
            };
            timer.Start();
        }
        else ShowPackageStatus();
        RefreshMessage();

        if (DisplayServer.GetName() == "headless" && ranked.IsInsideTree() && !ranked.Disabled)
            GD.Print("PA Ranked menu ready v1");
        if (OS.HasEnvironment("PA_STARTUP_DATA_DIRECTORY"))
            GD.Print($"PA menu history v1 count={_services.Recorder.History.Entries.Count}");
    }

    private void ShowPackageStatus()
    {
        var status = _services.Protection.Status;
        if (status.Provider == "signed")
            GD.Print($"Package check: {status.Claim} ({status.Detail}, {status.Repair?.Action.ToString() ?? "no policy"})");
        if (_services.Protection.TakeMenuWarning() is not { } warning) return;
        Message = Message is null ? warning : Message + "\n" + warning;
        RefreshMessage();
    }

    private void RefreshMessage()
    {
        if (Message is null) return;
        if (MessageLabel is null)
        {
            Label message = Ui.Text(Message, NeonTheme.MutedLabel);
            message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            message.CustomMinimumSize = new Vector2(900, 0);
            message.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
            MessageLabel = message;
            Content.AddChild(message);
        }
        else MessageLabel.Text = Message;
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
