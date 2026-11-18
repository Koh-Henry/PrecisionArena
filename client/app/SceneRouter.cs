using Godot;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Keeps one screen under ScreenRoot. Switches are deferred to the end of the frame, so a screen is never removed while it is handling input or a session event.</summary>
public sealed class SceneRouter
{
    private readonly Node _root;
    private readonly AppServices _services;

    public SceneRouter(Node root, AppServices services)
    {
        _root = root;
        _services = services;
    }

    public Node? Current { get; private set; }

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

    public void ShowResults(ResultsModel model)
    {
        var results = new ResultsScreen();
        results.Init(this, model);
        Show(results);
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

    private void Show(Node screen) => Callable.From(() => Replace(screen)).CallDeferred();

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
