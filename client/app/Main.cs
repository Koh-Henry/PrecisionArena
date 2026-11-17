using System;
using Godot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>M0 probe scene: exercises an exported property, a signal, and the engine-free Simulation library.</summary>
public partial class Main : Node
{
    [Signal]
    public delegate void ProbeCompletedEventHandler(int sum);

    [Export]
    public int Left { get; set; } = 40;

    [Export]
    public int Right { get; set; } = 2;

    public override void _Ready()
    {
        var sum = M0Probe.Add(Left, Right);
        var ok = sum == M0Probe.ExpectedSum;
        ProbeCompleted += s => GD.Print($"M0 signal received: sum={s}");
        EmitSignal(SignalName.ProbeCompleted, sum);
        GD.Print($"M0 {(ok ? "OK" : "FAIL")}: library sum={sum}, runtime={System.Environment.Version}, os={OS.GetName()}");

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--m0-smoke") >= 0)
            GetTree().Quit(ok ? 0 : 1);
    }
}
