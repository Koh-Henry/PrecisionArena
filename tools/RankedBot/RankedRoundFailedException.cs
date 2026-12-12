using System;

namespace PrecisionArena.RankedBot;

/// <summary>
/// The session failed the round: the server's error, such as <c>replaced</c>, or the client's own. The server can end a
/// round both ways at once (an aborted <c>roundEnded</c> and a closing error), so a bot round that the server aborted
/// ends either in this or in a report whose result is aborted, whichever reached the session first.
/// </summary>
public sealed class RankedRoundFailedException : InvalidOperationException
{
    public RankedRoundFailedException(string code, string detail)
        : base($"The ranked round failed: {code}: {detail}")
    {
        Code = code;
        Detail = detail;
    }

    /// <summary>A <see cref="PrecisionArena.Protocol.RankedErrorCodes"/> value, or the session's own error code.</summary>
    public string Code { get; }

    public string Detail { get; }
}
