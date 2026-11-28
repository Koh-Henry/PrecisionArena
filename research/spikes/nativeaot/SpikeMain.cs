using System;
using System.IO;
using Godot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Research.NativeAot;

/// <summary>
/// R1 NativeAOT spike: an exported property set by the scene, a signal, one scene reload, then a replay round trip of a
/// golden fixture through the reflection-based <see cref="ReplaySerializer"/>. Exits 0 only when every step passed.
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
        string? fixture = Array.Find(OS.GetCmdlineUserArgs(), a => a.StartsWith("--fixture=", StringComparison.Ordinal))?["--fixture=".Length..];
        if (fixture is null)
        {
            GD.PrintErr("AOT replay FAIL: pass -- --fixture=<path to a golden replay>");
            _ok = false;
        }
        else
        {
            try
            {
                ReplayReport report = ReplayRunner.Run(ReplaySerializer.Deserialize(File.ReadAllBytes(fixture)));
                GD.Print($"AOT replay {(report.Passed ? "OK" : "FAIL")}: {Path.GetFileName(fixture)}");
                _ok &= report.Passed;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"AOT replay FAIL: {ex.GetType().Name}: {ex.Message}");
                _ok = false;
            }
        }

        GetTree().Quit(_ok ? 0 : 1);
    }
}
