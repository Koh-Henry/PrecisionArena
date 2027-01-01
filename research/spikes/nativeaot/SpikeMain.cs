using System;
using System.IO;
using System.Text.Json;
using Godot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Research.NativeAot;

/// <summary>
/// R1 NativeAOT spike: an exported property set by the scene, a signal, one scene reload, then each golden fixture replayed
/// through the game's <see cref="ReplaySerializer"/> and the spike's own <see cref="ReplayJsonContext"/>.
/// Both use generated metadata. Only the scene steps and the spike reader determine the exit code.
/// </summary>
public partial class SpikeMain : Node
{
    private static int _loads;
    private static bool _ok = true;

    [Signal]
    public delegate void ProbedEventHandler(int value);

    [Export]
    public string Label { get; set; } = "default";

    public override void _Ready()
    {
        _loads++;
        GD.Print($"AOT load {_loads}: label={Label}, runtime={System.Environment.Version}, dynamicCode={System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");
        if (_loads == 1)
        {
            int received = 0;
            Probed += v => received = v;
            EmitSignal(SignalName.Probed, 42);
            _ok &= received == 42 && Label == "exported";
            GD.Print($"AOT signal {(received == 42 ? "OK" : "FAIL")}, export {(Label == "exported" ? "OK" : "FAIL")}");
            Callable.From(() => GetTree().ReloadCurrentScene()).CallDeferred();
            return;
        }

        GD.Print("AOT reload OK");
        string[] fixtures = Array.FindAll(OS.GetCmdlineUserArgs(), a => a.StartsWith("--fixture=", StringComparison.Ordinal));
        if (fixtures.Length == 0)
        {
            GD.PrintErr("AOT replay FAIL: pass -- --fixture=<path to a golden replay>");
            _ok = false;
        }

        foreach (string argument in fixtures)
        {
            string path = argument["--fixture=".Length..];
            Replay("shared generated context", path, json => ReplaySerializer.Deserialize(json));
            _ok &= Replay("spike generated context", path, json => JsonSerializer.Deserialize(json, ReplayJsonContext.Create().ReplayRecord)!);
        }

        GetTree().Quit(_ok ? 0 : 1);
    }

    private static bool Replay(string reader, string path, Func<byte[], ReplayRecord> read)
    {
        string name = $"AOT replay ({reader}) {Path.GetFileName(path)}";
        try
        {
            bool passed = ReplayRunner.Run(read(File.ReadAllBytes(path))).Passed;
            GD.Print($"{name}: {(passed ? "OK" : "FAIL")}");
            return passed;
        }
        catch (Exception ex)
        {
            GD.Print($"{name}: FAIL {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }
}
