using System;

namespace PrecisionArena.Simulation;

/// <summary>The replay is structurally invalid. The message starts with the offending path.</summary>
public sealed class InvalidReplayException : Exception
{
    public InvalidReplayException(string message)
        : base(message)
    {
    }
}
