using System;

namespace PrecisionArena.ClientCore;

public sealed class RankedSignInException(string code, string message) : Exception(message)
{
    public const string ConnectionFailed = "connectionFailed";
    public const string TimedOut = "timedOut";
    public const string PinMismatch = "pinMismatch";
    public const string SignedOut = "signedOut";
    public const string TicketFailed = "ticketFailed";

    /// <summary>A <see cref="PrecisionArena.Protocol.RankedErrorCodes"/> value, <see cref="RankedEnvironmentException"/> code or local sign-in code.</summary>
    public string Code { get; } = code;
}
