using System;

namespace PrecisionArena.ClientCore;

public sealed class RankedSignInException(string code, string message) : Exception(message)
{
    public const string ConnectionFailed = "connectionFailed";
    public const string TimedOut = "timedOut";
    public const string PinMismatch = "pinMismatch";
    public const string SignedOut = "signedOut";
    public const string TicketFailed = "ticketFailed";

    /// <summary>A <see cref="PrecisionArena.Protocol.RankedErrorCodes"/> value or a local sign-in failure code.</summary>
    public string Code { get; } = code;
}
