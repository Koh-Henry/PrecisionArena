using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Fixed heading, tabs and footer around a scrollable snapshot of global ranks.</summary>
public partial class StandingsTable : PanelContainer
{
    private const int RowHeight = 68;
    private const int VisibleRows = 7;
    private readonly ScrollContainer _scroll = new()
    {
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
        FocusMode = FocusModeEnum.All,
        DrawFocusBorder = true,
    };
    private readonly VBoxContainer _rows = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private readonly Label _message = Ui.Text("", NeonTheme.MutedLabel);
    private readonly Label _status = Ui.Text("", NeonTheme.MutedLabel);
    private readonly Label _note = Ui.Text("", NeonTheme.MutedLabel);
    private readonly List<Label> _names = [];
    private LeaderboardEntryDto[] _entries = [];
    private Button _top = null!;
    private Button _friends = null!;

    internal event Action<string>? Selected;
    internal event Action? RefreshRequested;

    public override void _Ready()
    {
        ThemeTypeVariation = NeonTheme.GlowPanel;
        CustomMinimumSize = new Vector2(1032, 0);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 24);
        AddChild(column);
        var heading = new HBoxContainer();
        heading.AddThemeConstantOverride("separation", 17);
        var title = Ui.Text("Leaderboard", NeonTheme.StatValue);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        heading.AddChild(title);
        var tabs = new ButtonGroup();
        _top = Ui.Toggle("Top 100", tabs, () => Selected?.Invoke(RankedLeaderboardKinds.Top));
        _friends = Ui.Toggle("Friends", tabs, () => Selected?.Invoke(RankedLeaderboardKinds.Friends));
        heading.AddChild(_top);
        heading.AddChild(_friends);
        column.AddChild(heading);

        var table = new VBoxContainer();
        table.AddThemeConstantOverride("separation", 0);
        column.AddChild(table);
        // Both the header and every row reserve the themed scrollbar width, even with no overflow.
        var gutter = new MarginContainer();
        gutter.AddThemeConstantOverride("margin_right", Mathf.CeilToInt(_scroll.GetVScrollBar().GetCombinedMinimumSize().X));
        gutter.AddChild(Row(null, false, false));
        table.AddChild(gutter);
        var body = new MarginContainer { CustomMinimumSize = new Vector2(0, RowHeight * VisibleRows) };
        table.AddChild(body);
        body.AddChild(_scroll);
        body.AddChild(_message);
        // Draw the Neon focus ring outside the scroll pane without insetting its cells.
        var focus = (StyleBox)_top.GetThemeStylebox("focus").Duplicate();
        focus.SetContentMarginAll(0);
        _scroll.AddThemeStyleboxOverride("focus", focus);
        _scroll.GuiInput += ScrollKeys;
        _rows.AddThemeConstantOverride("separation", 0);
        _scroll.AddChild(_rows);

        var footer = new HBoxContainer();
        var notes = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        _status.HorizontalAlignment = _note.HorizontalAlignment = HorizontalAlignment.Left;
        notes.AddChild(_status);
        notes.AddChild(_note);
        footer.AddChild(notes);
        footer.AddChild(Ui.Button("Refresh", () => RefreshRequested?.Invoke()));
        column.AddChild(footer);
    }

    public void Apply(RankedLobby lobby)
    {
        _top.ButtonPressed = lobby.Kind == RankedLeaderboardKinds.Top;
        _friends.ButtonPressed = !_top.ButtonPressed;
        _scroll.Visible = !lobby.Loading && lobby.Entries.Length > 0;
        _message.Visible = !_scroll.Visible;
        _message.Text = _message.Visible ? lobby.Status : "";
        _status.Text = _scroll.Visible ? lobby.Status : "";
        _note.Text = lobby.FriendNote;
        _note.Visible = !lobby.Loading && _note.Text.Length > 0;
        if (lobby.Loading) return;

        // Names and ping can arrive after the board. Only a new complete snapshot replaces controls.
        if (_entries != lobby.Entries)
        {
            foreach (Node child in _rows.GetChildren())
            {
                _rows.RemoveChild(child);
                child.QueueFree();
            }

            _names.Clear();
            _entries = lobby.Entries;
            _scroll.ScrollVertical = 0;
            foreach (var entry in _entries)
            {
                _rows.AddChild(Row(entry, entry.SteamId == lobby.SteamId, _names.Count % 2 == 0));
            }
        }

        for (int i = 0; i < _entries.Length; i++)
        {
            _names[i].Text = lobby.Name(_entries[i].SteamId);
        }
    }

    private Container Row(LeaderboardEntryDto? entry, bool own, bool striped)
    {
        var cells = new HBoxContainer();
        cells.AddThemeConstantOverride("separation", 24);
        string style = entry is null ? NeonTheme.TableHeaderLabel : "";
        void Number(string text, int width)
        {
            Label label = Ui.Text(text, style);
            label.CustomMinimumSize = new Vector2(width, 0);
            label.HorizontalAlignment = HorizontalAlignment.Right;
            cells.AddChild(label);
        }

        Number(entry?.Rank.ToString(CultureInfo.InvariantCulture) ?? "RANK", 130);
        var player = Ui.Text(entry is null ? "PLAYER" : "", style);
        player.HorizontalAlignment = HorizontalAlignment.Left;
        player.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        player.AutoTranslateMode = AutoTranslateModeEnum.Disabled;
        player.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        cells.AddChild(player);
        if (entry is not null) _names.Add(player);
        if (own) cells.AddChild(Ui.Text("YOU", NeonTheme.StripTitle));
        Number(entry is null ? "SCORE" : DisplayFormat.Score(entry.Score), 180);
        Number(entry?.Misses.ToString(CultureInfo.InvariantCulture) ?? "MISSES", 140);

        Container row;
        if (entry is null || own || striped)
        {
            row = new PanelContainer
            {
                ThemeTypeVariation = entry is null ? NeonTheme.TableHeader : own ? NeonTheme.BestCard : NeonTheme.RowStripe,
            };
        }
        else
        {
            var plain = new MarginContainer();
            plain.AddThemeConstantOverride("margin_left", 24);
            plain.AddThemeConstantOverride("margin_right", 24);
            row = plain;
        }
        row.CustomMinimumSize = new Vector2(0, entry is null ? 50 : RowHeight);
        row.AddChild(cells);
        return row;
    }

    private void ScrollKeys(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true } key) return;
        int delta = key.Keycode switch
        {
            Key.Up => -1,
            Key.Down => 1,
            Key.Pageup => -VisibleRows,
            Key.Pagedown => VisibleRows,
            _ => 0,
        };
        if (delta == 0) return;
        _scroll.ScrollVertical += delta * RowHeight;
        _scroll.AcceptEvent();
    }
}
