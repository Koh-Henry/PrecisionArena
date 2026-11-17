using System;
using Godot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Probe scene: exercises an exported property, a signal, and the engine-free Simulation library.</summary>
public partial class Main : Node
{
    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    [Signal]
    public delegate void ProbeCompletedEventHandler(string hash);

    [Export]
    public string ExpectedHash { get; set; } = PinnedStaticHash;

    public override void _Ready()
    {
        var hash = RulesetHash.Compute(Ruleset.StaticClickV1);
        var ok = hash == ExpectedHash;
        ProbeCompleted += h => GD.Print($"M2 signal received: hash={h}");
        EmitSignal(SignalName.ProbeCompleted, hash);
        GD.Print($"M2 {(ok ? "OK" : "FAIL")}: ruleset hash={hash}, runtime={System.Environment.Version}, os={OS.GetName()}");

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--m0-smoke") >= 0)
            GetTree().Quit(ok ? 0 : 1);
    }
}
