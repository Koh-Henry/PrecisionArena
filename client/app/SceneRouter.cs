using System;
using Godot;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Keeps one screen under ScreenRoot. Switches are deferred to the end of the frame, so a screen is never removed while it is handling input or a session event.</summary>
public sealed class SceneRouter
{
    private readonly Node _root;
    private readonly AppServices _services;
    private readonly Action _quit;

    public SceneRouter(Node root, AppServices services, Action quit)
    {
        _root = root;
        _services = services;
        _quit = quit;
    }

    public Node? Current { get; private set; }

    public void Quit() => _quit();

    public void ShowMenu(string? message = null)
    {
        var menu = new MainMenu();
        menu.Init(this, _services, message);
        Show(menu);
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

    private void Show(Node screen, Action? init = null) => Callable.From(() =>
    {
        init?.Invoke();
        Replace(screen);
    }).CallDeferred();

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
