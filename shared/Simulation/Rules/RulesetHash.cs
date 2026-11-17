using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace PrecisionArena.Simulation;

/// <summary>Identifies a ruleset configuration. It does not detect tampering.</summary>
public static class RulesetHash
{
    /// <summary>Lowercase hex SHA-256 of the canonical UTF-8 (no BOM) key=value form, every line ending in \n.</summary>
    public static string Compute(Ruleset r)
    {
        var sb = new StringBuilder();
        Line(sb, "rulesetVersion", r.RulesetVersion);
        Line(sb, "mode", (int)r.Mode);
        Line(sb, "tickRate", r.TickRate);
        Line(sb, "durationTicks", r.DurationTicks);
        Line(sb, "targetRadius", r.TargetRadius);
        Line(sb, "lifetimeTicks", r.LifetimeTicks);
        Line(sb, "moveSpeed", r.MoveSpeed);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void Line(StringBuilder sb, string key, int value) =>
        sb.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
}
