using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>The one place that names the practice modes: menu text, short labels and history strings.</summary>
public static class PracticeModes
{
    public static IReadOnlyList<PracticeMode> All { get; } =
        new[] { PracticeMode.Static, PracticeMode.Moving, PracticeMode.MovingAny, PracticeMode.Chaos };

    public static string MenuName(PracticeMode mode) => mode switch
    {
        PracticeMode.Static => "Static Click",
        PracticeMode.Moving => "Moving Click (side to side)",
        PracticeMode.MovingAny => "Moving: any direction",
        PracticeMode.Chaos => "Chaos",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public static string ShortName(PracticeMode mode) => mode switch
    {
        PracticeMode.Static => "Static",
        PracticeMode.Moving => "Moving",
        PracticeMode.MovingAny => "Moving: any direction",
        PracticeMode.Chaos => "Chaos",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public static string HistoryName(PracticeMode mode) => mode switch
    {
        PracticeMode.Static => PracticeSummary.StaticMode,
        PracticeMode.Moving => PracticeSummary.MovingMode,
        PracticeMode.MovingAny => PracticeSummary.MovingAnyMode,
        PracticeMode.Chaos => PracticeSummary.ChaosMode,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    public static bool TryParseHistoryName(string name, out PracticeMode mode)
    {
        foreach (PracticeMode candidate in All)
        {
            if (HistoryName(candidate) == name)
            {
                mode = candidate;
                return true;
            }
        }

        mode = default;
        return false;
    }

    public static PracticeMode FromTargetMode(TargetMode mode) => mode switch
    {
        TargetMode.Static => PracticeMode.Static,
        TargetMode.Moving => PracticeMode.Moving,
        TargetMode.MovingAny => PracticeMode.MovingAny,
        TargetMode.Chaos => PracticeMode.Chaos,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
}
