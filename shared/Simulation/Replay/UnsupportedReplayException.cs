using System;

namespace PrecisionArena.Simulation;

/// <summary>One of the five version fields is not supported by this build.</summary>
public sealed class UnsupportedReplayException : Exception
{
    public UnsupportedReplayException(string message)
        : base(message)
    {
    }
}
