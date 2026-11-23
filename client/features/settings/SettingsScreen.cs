using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Edits a draft of the settings in four sections; leaving the screen applies and saves it (never in the input path).</summary>
public partial class SettingsScreen : Control
{
    private const int ColumnWidth = 440;
    private const int Gutter = 14;
    private const int RowGap = 6;
    private const int SectionGap = 18;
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
    private Control? _seamCell;
    private Control[] _chooseCells = System.Array.Empty<Control>();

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

    /// <summary>The centred column that holds the heading, the four sections and Back.</summary>
    public Control Form { get; private set; } = null!;

    /// <summary>The global X of the boundary between the label column and the control column.</summary>
    public float Seam => _seamCell!.GlobalPosition.X;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
        _draft = services.Settings;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(2 * ColumnWidth, 0) };
        box.AddThemeConstantOverride("separation", 0);
        center.AddChild(box);
        Form = box;
        box.AddChild(Ui.Text("Settings", NeonTheme.HeadingLabel));

        BuildPractice(Section(box, "PRACTICE"));
        BuildMouseAndCursor(Section(box, "MOUSE & CURSOR"));
        BuildDisplayAndSound(Section(box, "DISPLAY & SOUND"));
        BuildData(Section(box, "DATA"));

        box.AddChild(new Control { CustomMinimumSize = new Vector2(0, SectionGap / 3) });
        BackButton = Ui.Button("Back", Leave);
        BackButton.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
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

    private static VBoxContainer Section(VBoxContainer form, string title)
    {
        form.AddChild(new Control { CustomMinimumSize = new Vector2(0, SectionGap) });
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", RowGap);
        body.AddChild(Ui.Text(title, NeonTheme.SectionLabel));
        form.AddChild(body);
        return body;
    }

    private static GridContainer Rows(VBoxContainer body)
    {
        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 0);
        grid.AddThemeConstantOverride("v_separation", RowGap);
        body.AddChild(grid);
        return grid;
    }

    /// <summary>A note under a section's rows: muted, centred and wrapped to the form's width instead of widening it.</summary>
    private static Label Note(VBoxContainer body, string text)
    {
        Label note = Ui.Text(text, NeonTheme.MutedLabel);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        body.AddChild(note);
        return note;
    }

    private void BuildPractice(VBoxContainer body)
    {
        GridContainer grid = Rows(body);
        Mode = new OptionButton { ClipText = true, FitToLongestItem = false, CustomMinimumSize = new Vector2(240, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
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
        _radiusValue = Value();
        Radius.ValueChanged += v => { _draft = _draft with { TargetRadius = (int)v }; Refresh(); };
        Row(grid, "Target radius", Radius, _radiusValue);

        Lifetime = Slider(RulesetCatalog.MinCustomLifetimeTicks, RulesetCatalog.MaxCustomLifetimeTicks, PracticeSettings.LifetimeStepTicks, _draft.LifetimeTicks);
        _lifetimeValue = Value();
        Lifetime.ValueChanged += v => { _draft = _draft with { LifetimeTicks = (int)v }; Refresh(); };
        Row(grid, "Target lifetime", Lifetime, _lifetimeValue);

        _chaosNote = Note(body, "Chaos targets stay until hit");
    }

    private void BuildMouseAndCursor(VBoxContainer body)
    {
        GridContainer grid = Rows(body);

        Sensitivity = Slider(PracticeSettings.MinSensitivityHundredths, PracticeSettings.MaxSensitivityHundredths, 1, _draft.SensitivityHundredths);
        SensitivityBox = new LineEdit { CustomMinimumSize = new Vector2(100, 0), Alignment = HorizontalAlignment.Center };
        SensitivityBox.Text = PracticeSettings.FormatSensitivity(_draft.SensitivityHundredths);
        Sensitivity.ValueChanged += v =>
        {
            _draft = _draft with { SensitivityHundredths = (int)v };
            SensitivityBox.Text = PracticeSettings.FormatSensitivity(_draft.SensitivityHundredths);
        };
        SensitivityBox.TextSubmitted += CommitSensitivity;
        SensitivityBox.FocusExited += () => CommitSensitivity(SensitivityBox.Text);
        Row(grid, "Sensitivity", Sensitivity, SensitivityBox);

        CursorLook = new OptionButton { ClipText = true, FitToLongestItem = false, CustomMinimumSize = new Vector2(200, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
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
        Row(grid, "Cursor style", CursorLook, null);
        ChooseImageButton = new Button { Text = "Choose image…", SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        ChooseImageButton.Pressed += ChooseImage;
        _chooseCells = Row(grid, string.Empty, ChooseImageButton, null);

        CursorSize = Slider(PracticeSettings.MinCursorSize, PracticeSettings.MaxCursorSize, PracticeSettings.CursorSizeStep, _draft.CursorSize);
        _sizeValue = Value();
        CursorSize.ValueChanged += v => { _draft = _draft with { CursorSize = (int)v }; Refresh(); };
        Row(grid, "Cursor size", CursorSize, _sizeValue);

        CursorTrail = new CheckBox { ButtonPressed = _draft.CursorTrail };
        CursorTrail.Toggled += on => { _draft = _draft with { CursorTrail = on }; Refresh(); };
        Row(grid, "Cursor trail", CursorTrail, null);

        Preview = new CursorPreview();
        Row(grid, "Preview", Preview, null);

        _customNote = Note(body, "Custom images may look blurry or off at some sizes.");
        _importLabel = Note(body, string.Empty);
        _importLabel.Visible = false;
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
        _volumeValue = Value();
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
        Note(body, "Changing radius or lifetime makes a custom configuration with its own personal bests.");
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
        new() { MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(280, 32), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };

    private static Label Value()
    {
        Label label = Ui.Text(string.Empty);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.CustomMinimumSize = new Vector2(90, 0);
        return label;
    }

    /// <summary>One form row (returns its two cells): the label right-aligned in a column of ColumnWidth, then the controls left-aligned in an equal column, so the boundary sits on the form's centre.</summary>
    private Control[] Row(GridContainer grid, string name, Control control, Control? extra)
    {
        Label label = Ui.Text(name);
        label.HorizontalAlignment = HorizontalAlignment.Right;
        label.VerticalAlignment = VerticalAlignment.Center;
        Control labelCell = Cell(label, right: Gutter, left: 0);
        grid.AddChild(labelCell);

        var controls = new HBoxContainer();
        controls.AddThemeConstantOverride("separation", 12);
        controls.AddChild(control);
        if (extra is not null)
        {
            controls.AddChild(extra);
        }

        Control cell = Cell(controls, right: 0, left: Gutter);
        _seamCell ??= cell;
        grid.AddChild(cell);
        return new[] { labelCell, cell };
    }

    private static MarginContainer Cell(Control child, int right, int left)
    {
        var cell = new MarginContainer { CustomMinimumSize = new Vector2(ColumnWidth, 0) };
        cell.AddThemeConstantOverride("margin_right", right);
        cell.AddThemeConstantOverride("margin_left", left);
        cell.AddChild(child);
        return cell;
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
        foreach (Control cell in _chooseCells)
        {
            cell.Visible = custom;
        }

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
