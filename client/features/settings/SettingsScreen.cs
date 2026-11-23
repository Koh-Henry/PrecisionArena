using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Edits a draft of the settings in four sections; leaving the screen applies and saves it (never in the input path).</summary>
public partial class SettingsScreen : Control
{
    private static readonly Color SectionColour = new(0.65f, 0.70f, 0.80f);
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeSettings _draft = null!;
    private Label _radiusValue = null!;
    private Label _lifetimeValue = null!;
    private Label _volumeValue = null!;
    private Label _sizeValue = null!;
    private Label _chaosNote = null!;
    private Label _customNote = null!;
    private Label _importLabel = null!;
    private FileDialog? _dialog;

    public OptionButton Mode { get; private set; } = null!;

    public HSlider Radius { get; private set; } = null!;

    public HSlider Lifetime { get; private set; } = null!;

    public HSlider Sensitivity { get; private set; } = null!;

    public LineEdit SensitivityBox { get; private set; } = null!;

    public OptionButton CursorLook { get; private set; } = null!;

    public Button ChooseImageButton { get; private set; } = null!;

    public HSlider CursorSize { get; private set; } = null!;

    public CheckBox CursorTrail { get; private set; } = null!;

    public CursorPreview Preview { get; private set; } = null!;

    /// <summary>The refusal from the last image import, or null when none was refused.</summary>
    public string? ImportMessage { get; private set; }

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
        var sections = new GridContainer { Columns = 2 };
        sections.AddThemeConstantOverride("h_separation", 32);
        sections.AddThemeConstantOverride("v_separation", 22);
        box.AddChild(sections);

        BuildPractice(Section(sections, "PRACTICE"));
        BuildMouseAndCursor(Section(sections, "MOUSE & CURSOR"));
        BuildDisplayAndSound(Section(sections, "DISPLAY & SOUND"));
        BuildData(Section(sections, "DATA"));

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

    /// <summary>Imports the chosen PNG (the file dialog's callback) and shows why it was refused, if it was.</summary>
    public void ImportCursorImage(string path)
    {
        ImportMessage = _services.CustomCursor.Import(path);
        _importLabel.Text = ImportMessage ?? "Custom image imported.";
        _importLabel.Visible = true;
        Preview.SetAppearance(_draft.CursorLook, _draft.CursorSize, _draft.CursorTrail);
    }

    private static VBoxContainer Section(GridContainer sections, string title)
    {
        Label label = Ui.Label(title, 22);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.CustomMinimumSize = new Vector2(220, 0);
        label.AddThemeColorOverride("font_color", SectionColour);
        sections.AddChild(label);
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 10);
        sections.AddChild(body);
        return body;
    }

    private static GridContainer Rows(VBoxContainer body)
    {
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 24);
        grid.AddThemeConstantOverride("v_separation", 12);
        body.AddChild(grid);
        return grid;
    }

    private void BuildPractice(VBoxContainer body)
    {
        GridContainer grid = Rows(body);
        Mode = new OptionButton();
        foreach (PracticeMode mode in PracticeModes.All)
        {
            Mode.AddItem(PracticeModes.MenuName(mode), (int)mode);
        }

        Mode.Selected = Mode.GetItemIndex((int)_draft.DefaultMode);
        Mode.ItemSelected += index =>
        {
            _draft = _draft with { DefaultMode = (PracticeMode)Mode.GetItemId((int)index) };
            Refresh();
        };
        Row(grid, "Default mode", Mode, null);

        Radius = Slider(RulesetCatalog.MinCustomRadius, RulesetCatalog.MaxCustomRadius, 1, _draft.TargetRadius);
        _radiusValue = Ui.Label(string.Empty, 24);
        Radius.ValueChanged += v => { _draft = _draft with { TargetRadius = (int)v }; Refresh(); };
        Row(grid, "Target radius", Radius, _radiusValue);

        Lifetime = Slider(RulesetCatalog.MinCustomLifetimeTicks, RulesetCatalog.MaxCustomLifetimeTicks, PracticeSettings.LifetimeStepTicks, _draft.LifetimeTicks);
        _lifetimeValue = Ui.Label(string.Empty, 24);
        Lifetime.ValueChanged += v => { _draft = _draft with { LifetimeTicks = (int)v }; Refresh(); };
        Row(grid, "Target lifetime", Lifetime, _lifetimeValue);

        _chaosNote = Ui.Label("Chaos targets stay until hit", 20);
        body.AddChild(_chaosNote);
    }

    private void BuildMouseAndCursor(VBoxContainer body)
    {
        GridContainer grid = Rows(body);

        Sensitivity = Slider(PracticeSettings.MinSensitivityHundredths, PracticeSettings.MaxSensitivityHundredths, 1, _draft.SensitivityHundredths);
        SensitivityBox = new LineEdit { CustomMinimumSize = new Vector2(90, 0), Alignment = HorizontalAlignment.Center };
        SensitivityBox.AddThemeFontSizeOverride("font_size", 24);
        SensitivityBox.Text = PracticeSettings.FormatSensitivity(_draft.SensitivityHundredths);
        Sensitivity.ValueChanged += v =>
        {
            _draft = _draft with { SensitivityHundredths = (int)v };
            SensitivityBox.Text = PracticeSettings.FormatSensitivity(_draft.SensitivityHundredths);
        };
        SensitivityBox.TextSubmitted += CommitSensitivity;
        SensitivityBox.FocusExited += () => CommitSensitivity(SensitivityBox.Text);
        Row(grid, "Sensitivity", Sensitivity, SensitivityBox);

        CursorLook = new OptionButton();
        foreach (ICursorLook look in CursorLooks.All)
        {
            CursorLook.AddItem(look.DisplayName);
        }

        CursorLook.Selected = LookIndex(_draft.CursorLook);
        CursorLook.ItemSelected += index =>
        {
            _draft = _draft with { CursorLook = CursorLooks.All[(int)index].Id };
            Refresh();
        };
        ChooseImageButton = new Button { Text = "Choose image…" };
        ChooseImageButton.Pressed += ChooseImage;
        Row(grid, "Cursor style", CursorLook, ChooseImageButton);

        CursorSize = Slider(PracticeSettings.MinCursorSize, PracticeSettings.MaxCursorSize, PracticeSettings.CursorSizeStep, _draft.CursorSize);
        _sizeValue = Ui.Label(string.Empty, 24);
        CursorSize.ValueChanged += v => { _draft = _draft with { CursorSize = (int)v }; Refresh(); };
        Row(grid, "Cursor size", CursorSize, _sizeValue);

        CursorTrail = new CheckBox { ButtonPressed = _draft.CursorTrail };
        CursorTrail.Toggled += on => { _draft = _draft with { CursorTrail = on }; Refresh(); };
        Row(grid, "Cursor trail", CursorTrail, null);

        _customNote = Ui.Label("Custom images may look blurry or off at some sizes.", 20);
        body.AddChild(_customNote);
        _importLabel = Ui.Label(string.Empty, 20);
        _importLabel.Visible = false;
        body.AddChild(_importLabel);
        Preview = new CursorPreview();
        body.AddChild(Preview);
    }

    private void BuildDisplayAndSound(VBoxContainer body)
    {
        GridContainer grid = Rows(body);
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
    }

    private void BuildData(VBoxContainer body)
    {
        GridContainer grid = Rows(body);
        SaveReplays = new CheckBox { ButtonPressed = _draft.SaveReplays };
        SaveReplays.Toggled += on => _draft = _draft with { SaveReplays = on };
        Row(grid, "Save replays (last 20)", SaveReplays, null);
        body.AddChild(Ui.Label("Changing radius or lifetime makes a custom configuration with its own personal bests.", 20));
    }

    private static int LookIndex(string id)
    {
        for (int i = 0; i < CursorLooks.All.Count; i++)
        {
            if (CursorLooks.All[i].Id == id)
            {
                return i;
            }
        }

        return 0;
    }

    private void CommitSensitivity(string text)
    {
        if (PracticeSettings.ParseSensitivity(text) is { } hundredths)
        {
            Sensitivity.Value = hundredths;
            _draft = _draft with { SensitivityHundredths = hundredths };
        }

        SensitivityBox.Text = PracticeSettings.FormatSensitivity(_draft.SensitivityHundredths);
    }

    private void ChooseImage()
    {
        if (_dialog is null)
        {
            _dialog = new FileDialog
            {
                UseNativeDialog = true,
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Access = FileDialog.AccessEnum.Filesystem,
                Filters = new[] { "*.png ; PNG images" },
            };
            _dialog.FileSelected += ImportCursorImage;
            AddChild(_dialog);
        }

        _dialog.PopupCentered(new Vector2I(800, 500));
    }

    private static HSlider Slider(int min, int max, int step, int value) =>
        new() { MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(420, 32) };

    private static void Row(GridContainer grid, string name, Control control, Control? value)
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
        _sizeValue.Text = _draft.CursorSize.ToString(CultureInfo.InvariantCulture);
        _chaosNote.Visible = _draft.DefaultMode == PracticeMode.Chaos;
        bool custom = _draft.CursorLook == "custom";
        ChooseImageButton.Visible = custom;
        _customNote.Visible = custom;
        Preview.SetAppearance(_draft.CursorLook, _draft.CursorSize, _draft.CursorTrail);
    }

    private void Leave()
    {
        CommitSensitivity(SensitivityBox.Text);
        (PracticeSettings settings, _) = _draft.Normalize(CursorLooks.Ids);
        _router.ShowMenu(_services.UpdateSettings(settings));
    }
}
