using System.Text.Json.Serialization;

namespace PrecisionArena.Protocol;

/// <summary>Source-generated metadata. Strictness flags live on the codec's runtime options.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RankedClientMessage))]
[JsonSerializable(typeof(RankedServerMessage))]
[JsonSerializable(typeof(LeaderboardMessage))]
[JsonSerializable(typeof(LeaderboardPageMessage))]
[JsonSerializable(typeof(LeaderboardBusyMessage))]
[JsonSerializable(typeof(LeaderboardEntryDto))]
internal sealed partial class RankedJsonContext : JsonSerializerContext;
