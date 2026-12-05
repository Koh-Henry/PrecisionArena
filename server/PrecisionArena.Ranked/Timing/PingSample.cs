using System.Text.Json.Serialization;

namespace PrecisionArena.Ranked;

public readonly record struct PingSample(long SentUs, long ReceivedUs)
{
    [JsonIgnore]
    public long RttUs => ReceivedUs - SentUs;
}
