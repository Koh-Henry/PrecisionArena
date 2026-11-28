using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>
/// Reads and writes a ranked round record with the replay format's settings: camelCase, indented with "\n" line ends,
/// unknown or duplicate members refused, and every ulong (the Steam ID and the motion seeds) as a decimal string.
/// </summary>
public static class RankedRecordSerializer
{
    public const int MaxBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = ReplaySerializer.CreateOptions();

    public static string Serialize(RankedRoundRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(record, Options);
    }

    /// <summary>Throws InvalidReplayException over <see cref="MaxBytes"/> and JsonException on a bad shape.</summary>
    public static RankedRoundRecord Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        int byteCount = Encoding.UTF8.GetByteCount(json);
        if (byteCount > MaxBytes)
        {
            throw new InvalidReplayException($"ranked record: input is {byteCount} bytes, the limit is {MaxBytes}");
        }

        RankedRoundRecord record = JsonSerializer.Deserialize<RankedRoundRecord>(json, Options)
            ?? throw new JsonException("ranked record: the payload is null");
        RequireEntries("replay.targets", record.Replay.Targets);
        RequireEntries("replay.shots", record.Replay.Shots);
        RequireEntries("envelope.targets", record.Envelope.Targets);
        RequireEntries("envelope.shots", record.Envelope.Shots);
        return record;
    }

    // RespectNullableAnnotations does not check collection elements, so a null entry survives deserialization.
    private static void RequireEntries<T>(string path, IReadOnlyList<T> items)
        where T : class
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
            {
                throw new JsonException($"{path}[{i}]: null entry");
            }
        }
    }
}
