using System;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Research.NativeBridge;

/// <summary>R1 native bridge inside Godot: loads pa_bridge.dll from beside the game assembly through the spike's session and exits 0 (active), 3 (clean failure) or 1.</summary>
public partial class BridgeMain : Node
{
    public override void _Ready()
    {
        string dll = Path.Combine(AppContext.BaseDirectory, "pa_bridge.dll");
        using var session = new NativeProbeSession(dll);
        session.Initialize();
        session.BeginRound(42);
        GD.Print($"BRIDGE {session.Status.ToLogLine()} (looked for {dll})");
        GetTree().Quit(session.Status.State == ProtectionState.Active ? 0 : session.Status.State == ProtectionState.Failed ? 3 : 1);
    }
}
