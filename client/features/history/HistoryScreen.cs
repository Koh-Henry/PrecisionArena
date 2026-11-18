using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Read-only history, newest first, with one personal best per configuration. All of it is editable local practice data.</summary>
public partial class HistoryScreen : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private VBoxContainer _bests = null!;

    public ItemList Entries { get; private set; } = null!;

    public OptionButton Filter { get; private set; } = null!;

    public Button BackButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
        {
            margin.AddThemeConstantOverride("margin_" + side, 48);
        }

        AddChild(margin);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        margin.AddChild(box);
        box.AddChild(Ui.Label("History — Local Practice", 48));

        Filter = new OptionButton();
        Filter.AddItem("All modes");
        Filter.AddItem("Static Click");
        Filter.AddItem("Moving Click");
        Filter.ItemSelected += _ => Populate();
        box.AddChild(Filter);
        box.AddChild(Ui.Label("Personal bests", 30));
        _bests = new VBoxContainer();
        box.AddChild(_bests);
        Entries = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        Entries.AddThemeFontSizeOverride("font_size", 22);
        box.AddChild(Entries);
        BackButton = Ui.Button("Back", () => _router.ShowMenu());
        box.AddChild(BackButton);
        Populate();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            _router.ShowMenu();
        }
    }

    private void Populate()
    {
        string? mode = Filter.Selected switch
        {
            1 => PracticeSummary.StaticMode,
            2 => PracticeSummary.MovingMode,
            _ => null,
        };
        PracticeHistory history = _services.Recorder.History;

        foreach (Node child in _bests.GetChildren())
        {
            child.QueueFree();
        }

        foreach (PracticeSummary best in history.Bests().Where(b => mode is null || b.Mode == mode))
        {
            _bests.AddChild(Ui.Label($"{DisplayFormat.Configuration(best)}: {best.Score} ({best.Misses} misses)", 22));
        }

        Entries.Clear();
        foreach (PracticeSummary entry in history.Entries.Reverse().Where(e => mode is null || e.Mode == mode))
        {
            Entries.AddItem(DisplayFormat.HistoryLine(entry, TimeZoneInfo.Local));
        }
    }
}
