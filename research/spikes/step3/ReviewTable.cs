using System;
using System.Text;

namespace PrecisionArena.ClientCore;

/// <summary>Only linked to internal offline research copies. No keys, paths or game state in the output.</summary>
public static class ReviewTable
{
    public static string Collect(string root, PackageTrust? trust)
    {
#if PA_SECOND_EXPORT
        const string prefix = "PA_TABLE B ";
#else
        const string prefix = "PA_TABLE A ";
#endif
        var table = new StringBuilder(prefix);
#if PA_NATIVE_COMPARATOR
        NativePolicy.Collect(root, trust ?? throw new InvalidOperationException(), table);
#else
        if (trust is not null) throw new InvalidOperationException();
        for (int i = 0; i < 216; ++i)
        {
            var answer = RepairDecision(i / 36, i / 6 % 6, i % 6);
            table.Append(answer.group).Append(answer.reason).Append(answer.action);
        }
#endif
        return table.ToString();
    }

#if !PA_NATIVE_COMPARATOR
    private static (int group, int reason, int action) RepairDecision(int game, int ranked, int protection)
    {
        if (game >= 2) return (1, game, 1);
        if (ranked >= 2) return (2, ranked, 2);
        if (protection >= 2) return (3, protection, 3);
        return (0, 0, 0);
    }
#endif
}

#if PA_NATIVE_COMPARATOR
internal static partial class NativePolicy
{
    [ThreadStatic] private static StringBuilder? _review;

    internal static void Collect(string root, PackageTrust trust, StringBuilder output)
    {
        // The existing bootstrap alone can lend a verified function during its normal locked lifetime.
        _review = output;
        try
        {
            if (trust.Kind != "offline" || PackageInspection.Check(root, trust, default).Claim != "files_match")
                throw new InvalidOperationException("Invalid comparison package.");
        }
        finally { _review = null; }
    }

    static partial void Review(Recommend recommend)
    {
        if (_review is not { } table) return;
        for (uint i = 0; i < 216; ++i)
        {
            if (recommend(1, (Observation)(i / 36), (Observation)(i / 6 % 6), (Observation)(i % 6), out var row, 12) != 0)
                throw new InvalidOperationException("Native fixture failed.");
            table.Append((uint)row.Group).Append((uint)row.Reason).Append((uint)row.Action);
        }
    }
}
#endif
