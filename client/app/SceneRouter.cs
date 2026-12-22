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

    public SceneRouter(Node root, AppServices services, RankedCoordinator ranked, Action quit)
    {
        _root = root;
        _services = services;
        _ranked = ranked;
        _quit = quit;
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

    public void ShowRankedLobby(RankedCoordinator app)
    {
        if (Current is RankedLobbyScreen || !RankedLobbyScreen.Displays(app)) return;

        ShowRanked(app, () =>
        {
            var lobby = new RankedLobbyScreen();
            lobby.Init(this, app);
            return lobby;
        });
    }

    public void ShowRankedRound(RankedCoordinator app)
    {
        if (app.View != RankedView.Round) return;

        ShowRanked(app, () =>
        {
            var round = new RankedRoundScreen();
            round.Init(this, _services, app);
            return round;
        });
    }

    public void ShowRankedResult(RankedCoordinator app)
    {
        if (!RankedResultScreen.Displays(app)) return;

        ShowRanked(app, () =>
        {
            var result = new RankedResultScreen();
            result.Init(this, app);
            return result;
        });
    }

    internal void LeaveRanked(RankedCoordinator app)
    {
        app.Leave();
        ShowRanked(app, () => Menu(null));
    }

    // Leaving or retrying invalidates queued switches before they can replace another screen.
    private void ShowRanked(RankedCoordinator app, Func<Node> create)
    {
        long attempt = app.AttemptId;
        RankedView destination = app.View;
        Callable.From(() =>
        {
            if (app.AttemptId == attempt && app.View == destination && GodotObject.IsInstanceValid(_root) && _root.IsInsideTree())
            {
                Replace(create());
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
