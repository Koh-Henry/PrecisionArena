using System.Collections.Generic;

namespace PrecisionArena.Simulation;

public sealed record ReplayReport(IReadOnlyList<string> Mismatches)
{
    public bool Passed => Mismatches.Count == 0;
}
