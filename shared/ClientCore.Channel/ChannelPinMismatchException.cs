using System;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>The server's public key does not match the pin, so the channel must not be trusted.</summary>
public sealed class ChannelPinMismatchException : Exception
{
    public ChannelPinMismatchException(Exception? inner = null)
        : base("The ranked server's key does not match the pin.", inner)
    {
    }
}
