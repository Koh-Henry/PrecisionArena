using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Read-only history, newest first, with one personal best per configuration. All of it is editable local practice data.</summary>
public partial class HistoryScreen : Control
{
    private const int ColumnWidth = 1380;
    private const int TableHeight = 300;
    private const int RowInset = 24;
    private const int CardsMaxHeight = 200;
    private static readonly string[] Headings = { "WHEN", "MODE", "RESULT", "SCORE", "ACCURACY", "HIT / MISS" };
    private static readonly float[] Ratios = { 1.5f, 1.6f, 1.4f, 1f, 1f, 1f };

    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private VBoxContainer _rows = null!;

    /// <summary>The centred column that holds the heading, filter, personal bests, table and Back.</summary>
    public Control Column { get; private set; } = null!;

    /// <summary>The personal-best cards; they wrap onto further lines when there are many.</summary>
    public Container BestCards { get; private set; } = null!;

    /// <summary>The box that holds <see cref="BestCards"/>; it grows with the cards up to a cap, then scrolls.</summary>
    public ScrollContainer BestScroll { get; private set; } = null!;

    /// <summary>How many rounds the table lists under the current filter.</summary>
    public int RowCount { get; private set; }

    public OptionButton Filter { get; private set; } = null!;

    public Button BackButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
        {
            margin.AddThemeConstantOverride("margin_" + side, 40);
        }

        AddChild(margin);
        var column = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(ColumnWidth, 0),
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
            Alignment = BoxContainer.AlignmentMode.Center,
        };
        column.AddThemeConstantOverride("separation", 14);
        margin.AddChild(column);
        Column = column;
        column.AddChild(Ui.Text("History", NeonTheme.HeadingLabel));

        Filter = new OptionButton { SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        Filter.AddItem("All modes");
        foreach (PracticeMode mode in PracticeModes.All)
        {
            Filter.AddItem(PracticeModes.MenuName(mode));
        }

        Filter.ItemSelected += _ => Populate();
        column.AddChild(Filter);
        column.AddChild(Ui.Text("PERSONAL BESTS", NeonTheme.SectionLabel));
        var cards = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.Center };
        cards.AddThemeConstantOverride("h_separation", 14);
        cards.AddThemeConstantOverride("v_separation", 10);
        var cardScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        cardScroll.AddChild(cards);
        cards.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        cards.MinimumSizeChanged += () => cardScroll.CustomMinimumSize = new Vector2(0, Mathf.Min(cards.GetCombinedMinimumSize().Y, CardsMaxHeight));
        column.AddChild(cardScroll);
        BestCards = cards;
        BestScroll = cardScroll;

        var table = new VBoxContainer();
        table.AddThemeConstantOverride("separation", 0);
        column.AddChild(table);
        PanelContainer header = new() { ThemeTypeVariation = NeonTheme.TableHeader };
        header.AddChild(RowOf(i => Ui.Text(Headings[i], NeonTheme.TableHeaderLabel)));
        var headerGutter = new MarginContainer();
        headerGutter.AddChild(header);
        table.AddChild(headerGutter);

        // The scrollbar is always shown, and the header reserves its themed width, so the columns line up with few rows or many.
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, TableHeight),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.ShowAlways,
        };
        table.AddChild(scroll);
        headerGutter.AddThemeConstantOverride("margin_right", (int)Mathf.Ceil(scroll.GetVScrollBar().GetCombinedMinimumSize().X));
        _rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _rows.AddThemeConstantOverride("separation", 0);
        scroll.AddChild(_rows);

        BackButton = Ui.Button("Back", () => _router.ShowMenu());
        BackButton.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        column.AddChild(BackButton);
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

    private static HBoxContainer RowOf(Func<int, Label> make)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 0);
        for (int i = 0; i < Ratios.Length; i++)
        {
            Label label = make(i);
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            label.SizeFlagsStretchRatio = Ratios[i];
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            row.AddChild(label);
        }

        return row;
    }

    private static void Clear(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private void Populate()
    {
        string? mode = Filter.Selected >= 1 ? PracticeModes.HistoryName(PracticeModes.All[Filter.Selected - 1]) : null;
        PracticeHistory history = _services.Recorder.History;

        Clear(BestCards);
        foreach (PracticeSummary best in history.Bests().Where(b => mode is null || b.Mode == mode))
        {
            var card = new PanelContainer { ThemeTypeVariation = NeonTheme.BestCard };
            var text = new VBoxContainer();
            text.AddThemeConstantOverride("separation", 0);
            text.AddChild(Ui.Text(DisplayFormat.Score(best.Score), NeonTheme.StatValue));
            text.AddChild(Ui.Text(DisplayFormat.Configuration(best), NeonTheme.StatCaption));
            card.AddChild(text);
            BestCards.AddChild(card);
        }

        Clear(_rows);
        RowCount = 0;
        TimeZoneInfo zone = TimeZoneInfo.Local;
        foreach (PracticeSummary entry in history.Entries.Reverse().Where(e => mode is null || e.Mode == mode))
        {
            HistoryRowText row = DisplayFormat.HistoryRow(entry, zone);
            string[] cells = { row.When, row.Mode, row.Result, row.Score, row.Accuracy, row.HitsMisses };
            HBoxContainer line = RowOf(i => Ui.Text(cells[i], i == 2 && row.Aborted ? NeonTheme.AbortedText : string.Empty));
            _rows.AddChild(Inset(line, RowCount % 2 == 0));
            RowCount++;
        }
    }

    /// <summary>The row with the table's side padding, on a faint stripe for every other row.</summary>
    private static Container Inset(Control line, bool striped)
    {
        if (striped)
        {
            var stripe = new PanelContainer { ThemeTypeVariation = NeonTheme.RowStripe };
            stripe.AddChild(line);
            return stripe;
        }

        var plain = new MarginContainer();
        plain.AddThemeConstantOverride("margin_left", RowInset);
        plain.AddThemeConstantOverride("margin_right", RowInset);
        plain.AddThemeConstantOverride("margin_top", 6);
        plain.AddThemeConstantOverride("margin_bottom", 6);
        plain.AddChild(line);
        return plain;
    }
}
