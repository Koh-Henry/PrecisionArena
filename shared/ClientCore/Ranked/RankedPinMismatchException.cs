using System;

namespace PrecisionArena.ClientCore;

/// <summary>A transport's connect failed because the server presented a key that does not match the pin.</summary>
public sealed class RankedPinMismatchException : Exception
{
    public RankedPinMismatchException(Exception? inner = null)
        : base("The server's key does not match the pin.", inner)
    {
    }
}
