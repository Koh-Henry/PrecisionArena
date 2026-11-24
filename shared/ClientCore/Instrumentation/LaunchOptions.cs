using System;
using System.Collections.Generic;

namespace PrecisionArena.ClientCore;

public enum DiagnosticsLevel { Off, Timing, Samples }

public enum InputAccumulation { Default, OffDuringRounds }

/// <summary>
/// User arguments after <c>--</c>. Diagnostics are off unless asked for. Unknown, duplicate or malformed arguments each add
/// a warning and are otherwise ignored (the first occurrence wins), so a typo never stops the game.
/// </summary>
public sealed record LaunchOptions(DiagnosticsLevel Diagnostics, InputAccumulation Accumulation, bool M0Smoke, IReadOnlyList<string> Warnings)
{
    public const string M0SmokeArgument = "--m0-smoke";
    public const string DiagnosticsArgument = "--diagnostics";
    public const string AccumulationArgument = "--input-accumulation";

    public static LaunchOptions Default { get; } = new(DiagnosticsLevel.Off, InputAccumulation.Default, false, Array.Empty<string>());

    public static LaunchOptions Parse(IReadOnlyList<string> userArgs)
    {
        ArgumentNullException.ThrowIfNull(userArgs);
        DiagnosticsLevel? diagnostics = null;
        InputAccumulation? accumulation = null;
        bool smoke = false;
        var warnings = new List<string>();
        foreach (string arg in userArgs)
        {
            int equals = arg.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? arg : arg[..equals];
            string? value = equals < 0 ? null : arg[(equals + 1)..];
            switch (name)
            {
                case M0SmokeArgument when value is null:
                    if (smoke)
                    {
                        warnings.Add(Duplicate(arg));
                    }

                    smoke = true;
                    break;
                case DiagnosticsArgument:
                    DiagnosticsLevel? level = value switch
                    {
                        null or "timing" => DiagnosticsLevel.Timing,
                        "samples" => DiagnosticsLevel.Samples,
                        _ => null,
                    };
                    Set(ref diagnostics, level, arg, warnings);
                    break;
                case AccumulationArgument:
                    InputAccumulation? mode = value switch
                    {
                        "default" => InputAccumulation.Default,
                        "off-during-rounds" => InputAccumulation.OffDuringRounds,
                        _ => null,
                    };
                    Set(ref accumulation, mode, arg, warnings);
                    break;
                default:
                    warnings.Add($"unknown argument '{arg}'");
                    break;
            }
        }

        return new LaunchOptions(diagnostics ?? DiagnosticsLevel.Off, accumulation ?? InputAccumulation.Default, smoke, warnings);
    }

    private static void Set<T>(ref T? slot, T? parsed, string arg, List<string> warnings)
        where T : struct
    {
        if (parsed is null)
        {
            warnings.Add($"malformed argument '{arg}'");
        }
        else if (slot is not null)
        {
            warnings.Add(Duplicate(arg));
        }
        else
        {
            slot = parsed;
        }
    }

    private static string Duplicate(string arg) => $"duplicate argument '{arg}' (the first one is used)";
}
