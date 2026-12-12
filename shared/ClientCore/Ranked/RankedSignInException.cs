using System;

namespace PrecisionArena.ClientCore;

public sealed class RankedSignInException(string code, string message) : Exception(message)
{
    public const string ConnectionFailed = "connectionFailed";
    public const string TimedOut = "timedOut";
    public const string PinMismatch = "pinMismatch";

    /// <summary>A <see cref="PrecisionArena.Protocol.RankedErrorCodes"/> value, <see cref="ConnectionFailed"/>, <see cref="TimedOut"/> or <see cref="PinMismatch"/>.</summary>
    public string Code { get; } = code;
}
