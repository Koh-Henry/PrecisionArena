using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Edits a draft of the settings; leaving the screen applies and saves it (never in the input path).</summary>
public partial class SettingsScreen : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeSettings _draft = null!;
    private Label _radiusValue = null!;
    private Label _lifetimeValue = null!;
    private Label _volumeValue = null!;

    public OptionButton Mode { get; private set; } = null!;

    public HSlider Radius { get; private set; } = null!;

    public HSlider Lifetime { get; private set; } = null!;

    public CheckBox Fullscreen { get; private set; } = null!;

    public HSlider Volume { get; private set; } = null!;

    public CheckBox SaveReplays { get; private set; } = null!;

    public Button BackButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
        _draft = services.Settings;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 16);
        center.AddChild(box);
        box.AddChild(Ui.Label("Settings", 56));
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 24);
        grid.AddThemeConstantOverride("v_separation", 14);
        box.AddChild(grid);

        Mode = new OptionButton();
        Mode.AddItem("Static Click", (int)PracticeMode.Static);
        Mode.AddItem("Moving Click", (int)PracticeMode.Moving);
        Mode.Selected = (int)_draft.DefaultMode;
        Mode.ItemSelected += index => _draft = _draft with { DefaultMode = (PracticeMode)Mode.GetItemId((int)index) };
        Row(grid, "Default mode", Mode, null);

        Radius = Slider(RulesetCatalog.MinCustomRadius, RulesetCatalog.MaxCustomRadius, 1, _draft.TargetRadius);
        _radiusValue = Ui.Label(string.Empty, 24);
        Radius.ValueChanged += v => { _draft = _draft with { TargetRadius = (int)v }; Refresh(); };
        Row(grid, "Target radius", Radius, _radiusValue);

        Lifetime = Slider(RulesetCatalog.MinCustomLifetimeTicks, RulesetCatalog.MaxCustomLifetimeTicks, PracticeSettings.LifetimeStepTicks, _draft.LifetimeTicks);
        _lifetimeValue = Ui.Label(string.Empty, 24);
        Lifetime.ValueChanged += v => { _draft = _draft with { LifetimeTicks = (int)v }; Refresh(); };
        Row(grid, "Target lifetime", Lifetime, _lifetimeValue);

        Fullscreen = new CheckBox { ButtonPressed = _draft.Fullscreen };
        // Fullscreen and volume take effect at once so the player can see and hear them; all settings are saved on leaving.
        Fullscreen.Toggled += on =>
        {
            _draft = _draft with { Fullscreen = on };
            AppServices.ApplyFullscreen(_draft);
        };
        Row(grid, "Fullscreen", Fullscreen, null);

        Volume = Slider(0, 100, 5, _draft.MasterVolumePercent);
        _volumeValue = Ui.Label(string.Empty, 24);
        Volume.ValueChanged += v =>
        {
            _draft = _draft with { MasterVolumePercent = (int)v };
            AppServices.ApplyVolume(_draft);
            Refresh();
        };
        Row(grid, "Volume", Volume, _volumeValue);

        SaveReplays = new CheckBox { ButtonPressed = _draft.SaveReplays };
        SaveReplays.Toggled += on => _draft = _draft with { SaveReplays = on };
        Row(grid, "Save replays (last 20)", SaveReplays, null);

        box.AddChild(Ui.Label("Changing radius or lifetime makes a custom configuration with its own personal bests.", 20));
        BackButton = Ui.Button("Back", Leave);
        box.AddChild(BackButton);
        Refresh();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            Leave();
        }
        else if (@event.IsActionPressed(InputActions.ToggleFullscreen))
        {
            // Handled here rather than in Main, so the checkbox (and the draft saved on leaving) stays in step with the window.
            GetViewport().SetInputAsHandled();
            Fullscreen.ButtonPressed = !Fullscreen.ButtonPressed;
        }
    }

    private static HSlider Slider(int min, int max, int step, int value) =>
        new() { MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(420, 32) };

    private static void Row(GridContainer grid, string name, Control control, Label? value)
    {
        grid.AddChild(Ui.Label(name, 26));
        grid.AddChild(control);
        grid.AddChild(value ?? new Label());
    }

    private void Refresh()
    {
        _radiusValue.Text = _draft.TargetRadius.ToString(CultureInfo.InvariantCulture);
        _lifetimeValue.Text = DisplayFormat.Seconds(_draft.LifetimeTicks, RulesetCatalog.TickRateFor(_draft.DefaultMode)) + " s";
        _volumeValue.Text = _draft.MasterVolumePercent.ToString(CultureInfo.InvariantCulture) + "%";
    }

    private void Leave()
    {
        (PracticeSettings settings, _) = _draft.Normalize(CursorLooks.Ids);
        _router.ShowMenu(_services.UpdateSettings(settings));
    }
}
