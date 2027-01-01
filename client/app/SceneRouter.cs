using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Keeps one screen under ScreenRoot. Switches are deferred to the end of the frame, so a screen is never removed while it is handling input or a session event.</summary>
public sealed class SceneRouter
{
    private readonly Node _root;
    private readonly AppServices _services;
    private readonly RankedCoordinator _ranked;
    private readonly Action _quit;
    private (long AttemptId, RankedView View) _rankedRoute;

    public SceneRouter(Node root, AppServices services, RankedCoordinator ranked, Action quit)
    {
        _root = root;
        _services = services;
        _ranked = ranked;
        _quit = quit;
        _ranked.Changed += OnRankedChanged;
    }

    public Node? Current { get; private set; }

    public void Quit() => _quit();

    public void ShowMenu(string? message = null) => Show(Menu(message));

    private MainMenu Menu(string? message)
    {
        var menu = new MainMenu();
        menu.Init(this, _services, message);
        return menu;
    }

    public void OpenRanked()
    {
        if (Current is MainMenu && _ranked.View == RankedView.Closed) _ranked.Open();
    }

    private void OnRankedChanged()
    {
        // A local screen switch also closes Ranked. Only an explicit exit needs a menu.
        if (_ranked.View != RankedView.Closed) ShowRanked();
    }

    internal void LeaveRanked()
    {
        _ranked.Leave();
        ShowRanked();
    }

    private void ShowRanked()
    {
        // A sign-in can fail before the first route runs. Queue each new destination,
        // leaving data-only changes (including pings) to the current screen.
        var route = (_ranked.AttemptId, _ranked.View);
        if (_rankedRoute == route) return;
        _rankedRoute = route;

        Callable.From(() =>
        {
            if (route != (_ranked.AttemptId, _ranked.View) || !GodotObject.IsInstanceValid(_root) || !_root.IsInsideTree()) return;

            if (route.View == RankedView.Closed)
            {
                Replace(Menu(null));
            }
            else if (route.View == RankedView.Round)
            {
                var round = new RankedRoundScreen();
                round.Init(this, _services, _ranked);
                Replace(round);
            }
            else if (RankedResultScreen.Displays(_ranked))
            {
                var result = new RankedResultScreen();
                result.Init(this, _ranked);
                Replace(result);
            }
            else if (Current is not RankedLobbyScreen && RankedLobbyScreen.Displays(_ranked))
            {
                var lobby = new RankedLobbyScreen();
                lobby.Init(this, _ranked);
                Replace(lobby);
            }
        }).CallDeferred();
    }

    public void ShowPractice(SessionStartRequest request)
    {
        var practice = new PracticeScreen();
        practice.Init(this, _services, request);
        Show(practice);
    }

    /// <summary>The round's record is attached when the switch runs: recording is deferred too and was queued first.</summary>
    public void ShowResults(ResultsModel model)
    {
        var results = new ResultsScreen();
        Show(results, () => results.Init(this, model with { Record = model.Record ?? _services.RecordFor(model.Result.RoundId) }));
    }

    public void ShowHistory()
    {
        var history = new HistoryScreen();
        history.Init(this, _services);
        Show(history);
    }

    public void ShowSettings()
    {
        var settings = new SettingsScreen();
        settings.Init(this, _services);
        Show(settings);
    }

    private void Show(Node screen, Action? init = null)
    {
        // A local action can win while sign-in is still queued on the visible menu.
        _ranked.Leave();
        Callable.From(() =>
        {
            init?.Invoke();
            Replace(screen);
        }).CallDeferred();
    }

    private void Replace(Node screen)
    {
        if (Current is { } old)
        {
            _root.RemoveChild(old);
            old.QueueFree();
        }

        Current = screen;
        _root.AddChild(screen);
    }
}
