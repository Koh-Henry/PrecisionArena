using System;

namespace PrecisionArena.Server;

/// <summary>One committed receipt or one closing error for the connection that submitted the round.</summary>
public sealed record SaveOutcome
{
    public SaveOutcome(SaveReceipt? receipt, string? errorCode)
    {
        if ((receipt is null) == (errorCode is null))
        {
            throw new ArgumentException("A save must have exactly one receipt or error.");
        }

        Receipt = receipt;
        ErrorCode = errorCode;
    }

    public SaveReceipt? Receipt { get; }

    public string? ErrorCode { get; }
}
