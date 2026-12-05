using System;

namespace PrecisionArena.ClientCore;

public sealed class RankedSignInException(string code, string message) : Exception(message)
{
    public const string ConnectionFailed = "connectionFailed";
    public const string TimedOut = "timedOut";

    /// <summary>A <see cref="PrecisionArena.Protocol.RankedErrorCodes"/> value, <see cref="ConnectionFailed"/> or <see cref="TimedOut"/>.</summary>
    public string Code { get; } = code;
}
