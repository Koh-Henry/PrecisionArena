using System.Collections.Generic;
using System.Globalization;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>One row of the spec's network table: the shaping to apply and the budget the ranked transport has to meet under it.</summary>
/// <param name="RttMs">Round-trip time; netem delays each direction by half of it.</param>
/// <param name="LossPercent">Packet loss per direction.</param>
/// <param name="JitterMs">Total jitter; netem applies half of it per direction.</param>
/// <param name="MinAcceptedPercent">Least share of fired shots the server must accept.</param>
/// <param name="MaxLostSecondsPerRound">Most round time lost to late changes, as a mean over the profile's rounds.</param>
public sealed record GateProfile(string Name, int RttMs, double LossPercent, int JitterMs, double MinAcceptedPercent, double MaxLostSecondsPerRound)
{
    public static IReadOnlyList<GateProfile> All { get; } =
    [
        new("A", 30, 0, 5, 99.9, 0.1),
        new("B", 100, 1, 10, 99.5, 0.5),
        new("C", 150, 2, 15, 99.0, 1.0),
    ];

    /// <summary>The <c>tc qdisc ... netem</c> arguments for one direction on the loopback interface.</summary>
    public string NetemArguments => string.Create(
        CultureInfo.InvariantCulture,
        $"delay {RttMs / 2}ms {JitterMs / 2.0}ms distribution normal loss {LossPercent}%");
}
