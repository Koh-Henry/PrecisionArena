namespace PrecisionArena.Protocol;

/// <summary>The numbers the ranked round channel is built on, shared by the server and the game.</summary>
public static class ChannelLimits
{
    /// <summary>Largest plaintext datagram.</summary>
    public const int MaxDatagramBytes = 1200;

    /// <summary>Largest single message.</summary>
    public const int MaxMessageBytes = 1100;

    /// <summary>
    /// A non-closing <c>error</c> sent on the round channel carries at most this many characters; the server
    /// truncates to it. Closing errors stay on WSS, where the validator allows 256.
    /// </summary>
    public const int MaxChannelErrorMessageLength = 128;

    /// <summary>How long an unacknowledged message waits before it is sent again: two ticks.</summary>
    public const long ResendIntervalUs = 16_667;

    /// <summary>Messages sent but not yet acknowledged; the 65th overflows.</summary>
    public const int MaxUnacknowledged = 64;

    /// <summary>Messages held ahead of the next expected one.</summary>
    public const int MaxHeldOutOfOrder = 64;

    /// <summary>More datagrams than this from one peer in a second is a flood.</summary>
    public const int MaxDatagramsPerSecond = 250;

    public const int HandshakeTimeoutMs = 5000;
    public const int HandshakeResendMs = 250;

    /// <summary>How long a handshake datagram that arrived ahead of its predecessor waits for it before the gap counts as lost.</summary>
    public const int HandshakeReorderHoldMs = 30;

    /// <summary>How long after <c>bind</c> the connection may still switch to the channel.</summary>
    public const int SwitchWindowMs = 10_000;

    /// <summary>The game gives up on the channel this long after <c>channelOffer</c>.</summary>
    public const int GiveUpMs = 5000;

    /// <summary>Random bytes in a token; it is sent as twice as many lowercase hex characters.</summary>
    public const int TokenBytes = 32;

    public const int MaxSessions = 64;
    public const int MaxSessionsPerAddress = 4;

    /// <summary>The UDP payload size handed to DTLS.</summary>
    public const int UdpPayloadLimit = 1472;

    public const byte FrameVersion = 1;
}
