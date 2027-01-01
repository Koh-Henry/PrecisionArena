using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Pumps one session per frame, before other _Process work, and disposes it when the screen leaves the tree. With diagnostics on, times each pump.</summary>
public partial class SessionController : Node
{
    private RoundDiagnostics? _diagnostics;

    public ISessionClient Session { get; private set; } = null!;

    public void Init(ISessionClient session, RoundDiagnostics? diagnostics = null)
    {
        Session = session;
        _diagnostics = diagnostics;
    }

    public override void _Ready() => ProcessPriority = -10;

    public override void _Process(double delta)
    {
        if (_diagnostics is null)
        {
            Session.Pump();
            return;
        }

        _diagnostics.Pump(Session);
    }

    public override void _ExitTree() => Session.Dispose();
}
