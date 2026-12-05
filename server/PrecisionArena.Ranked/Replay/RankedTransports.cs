namespace PrecisionArena.Ranked;

/// <summary>The path a ranked round's messages travelled: the UDP round channel, or the WSS connection.</summary>
public static class RankedTransports
{
    public const string Channel = "channel";

    public const string Wss = "wss";

    public static bool IsKnown(string? transport) => transport is Channel or Wss;
}
