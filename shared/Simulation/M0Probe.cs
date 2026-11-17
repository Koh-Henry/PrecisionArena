namespace PrecisionArena.Simulation;

/// <summary>M0 toolchain probe: proves the client can call an engine-free library. Replaced by real rules in M2.</summary>
public static class M0Probe
{
    public const int ExpectedSum = 42;

    public static int Add(int a, int b) => checked(a + b);
}
