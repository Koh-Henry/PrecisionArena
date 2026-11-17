namespace PrecisionArena.Protocol;

public static class ProtocolVersion
{
    public const int Current = 1;

    public static bool IsSupported(int version) => version == Current;
}
