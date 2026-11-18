using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Pumps one session per frame, before other _Process work, and disposes it when the screen leaves the tree.</summary>
public partial class SessionController : Node
{
    public ISessionClient Session { get; private set; } = null!;

    public void Init(ISessionClient session) => Session = session;

    public override void _Ready() => ProcessPriority = -10;

    public override void _Process(double delta) => Session.Pump();

    public override void _ExitTree() => Session.Dispose();
}
