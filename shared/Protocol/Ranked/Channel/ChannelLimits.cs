namespace PrecisionArena.Protocol;

/// <summary>Ranked round channel limits shared by the game and the server.</summary>
public static class ChannelLimits
{
    /// <summary>Plaintext size before DTLS framing.</summary>
    public const int MaxDatagramBytes = 1200;

    public const int MaxMessageBytes = 1100;

    /// <summary>
    /// The server truncates non-closing errors so escaped JSON fits in one channel message.
    /// Closing errors stay on WSS and use <see cref="PayloadLimits.MaxMessageLength"/>.
    /// </summary>
    public const int MaxChannelErrorMessageLength = 128;

    /// <summary>How long an unacknowledged message waits before it is sent again: two ticks.</summary>
    public const long ResendIntervalUs = 16_667;

    public const int MaxUnacknowledged = 64;

    /// <summary>Messages held ahead of the next expected one.</summary>
    public const int MaxHeldOutOfOrder = 64;

    /// <summary>More datagrams than this from one peer in a second is a flood.</summary>
    public const int MaxDatagramsPerSecond = 250;

    public const int HandshakeTimeoutMs = 5000;
    public const int HandshakeResendMs = 250;

    /// <summary>How long a handshake datagram that arrived ahead of its predecessor waits for it before the gap counts as lost.</summary>
    public const int HandshakeReorderHoldMs = 30;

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
