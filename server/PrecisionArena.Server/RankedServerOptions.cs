using System;

namespace PrecisionArena.Server;

/// <summary>The "Ranked" configuration section.</summary>
public sealed class RankedServerOptions
{
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7443;
    public string CertificatePath { get; set; } = "";
    public string? CertificatePassword { get; set; }
    /// <summary>Absolute path to the ranked SQLite file shared by the server and local admin commands.</summary>
    public string DatabasePath { get; set; } = "";
    /// <summary>Refuse startup if the ranked database is missing or uninitialized.</summary>
    public bool RequireExistingDatabase { get; set; }
    public int HelloTimeoutMs { get; set; } = 5000;
    public int VerifyTimeoutMs { get; set; } = 10000;
    public int PongTimeoutMs { get; set; } = 3000;
    public int OutboxCapacity { get; set; } = 256;

    /// <summary>The most TCP connections from accept through TLS and any WebSocket upgrade.</summary>
    public int MaxTcpConnections { get; set; } = 96;

    /// <summary>The most TCP connections open at once from one IP address.</summary>
    public int MaxTcpConnectionsPerAddress { get; set; } = 8;

    /// <summary>How long an admitted TCP connection may take to finish TLS.</summary>
    public int TlsHandshakeTimeoutMs { get; set; } = 10000;

    /// <summary>Open WebSockets count even while signing in. Excess clients receive busy.</summary>
    public int MaxConnections { get; set; } = 64;

    /// <summary>The most WebSockets open at once from one IP address, counting those still signing in.</summary>
    public int MaxConnectionsPerAddress { get; set; } = 4;

    /// <summary>When false there's no UDP round channel and no <c>channelOffer</c>: everything uses WSS.</summary>
    public bool ChannelEnabled { get; set; } = true;

    /// <summary>The UDP port the round channel listens on; null means the same number as <see cref="Port"/>.</summary>
    public int? ChannelPort { get; set; }

    /// <summary>The port <c>channelOffer</c> names, for a server behind port forwarding; null means the bound UDP port.</summary>
    public int? ChannelAdvertisedPort { get; set; }

    /// <summary>How long after <c>channelOffer</c> a connection may still switch to the channel.</summary>
    public int ChannelSwitchWindowMs { get; set; } = 10000;

    /// <summary>How often the server sends a WebSocket ping frame.</summary>
    public int KeepAliveIntervalMs { get; set; } = 5000;

    /// <summary>How long the server waits for the answer to a ping frame before it closes the connection.</summary>
    public int KeepAliveTimeoutMs { get; set; } = 15000;

    /// <summary>The most rounds running at once, across all connections; a start over it is answered with busy.</summary>
    public int MaxRounds { get; set; } = 32;

    /// <summary>The most messages one connection may send within a second, on either path; more closes it with rateLimited.</summary>
    public int MaxMessagesPerSecond { get; set; } = 40;

    /// <summary>The most shots one connection may send within a second; more closes it with rateLimited.</summary>
    public int MaxShotsPerSecond { get; set; } = 20;

    /// <summary>The most shots in one round; one more closes the connection with rateLimited.</summary>
    public int MaxShotsPerRound { get; set; } = 1500;

    /// <summary>How long a stopping server lets the rounds already running play on before it aborts them; 0 aborts them at once.</summary>
    public int ShutdownDrainMs { get; set; } = 70000;

    /// <summary>How often the server logs one line of counts.</summary>
    public int StatsIntervalMs { get; set; } = 60000;

    /// <summary>The most datagrams per second one address may send the round channel before they have passed the DTLS cookie exchange; more are dropped unanswered.</summary>
    public int ChannelMaxUnverifiedPerAddressPerSecond { get; set; } = 10;

    /// <summary>With less than this free on the database's disk, no new round starts.</summary>
    public int MinFreeDiskMb { get; set; } = 1024;

    /// <summary>How many rounds one player may start at once before <see cref="RoundStartIntervalMs"/> applies.</summary>
    public int RoundStartBurst { get; set; } = 10;

    /// <summary>After the burst, a player may start one round per this long.</summary>
    public int RoundStartIntervalMs { get; set; } = 3000;

    /// <summary>How often the server asks the store about blocks and reads the free disk space.</summary>
    public int StoreWatchIntervalMs { get; set; } = 1000;

    /// <summary>Checked before binding either listener. The registry and start limiter constructors check their own limits.</summary>
    internal void Validate()
    {
        // Zero asks the OS for a listening port, but cannot be advertised to a client.
        if (Port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), Port, "Ranked:Port must be a port from 0 to 65535.");
        }

        if (ChannelPort is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(ChannelPort), ChannelPort, "Ranked:ChannelPort must be a port from 0 to 65535.");
        }

        if (ChannelAdvertisedPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(ChannelAdvertisedPort), ChannelAdvertisedPort, "Ranked:ChannelAdvertisedPort must be a port from 1 to 65535.");
        }

        if (ShutdownDrainMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ShutdownDrainMs), ShutdownDrainMs, "Ranked:ShutdownDrainMs must not be negative.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(MinFreeDiskMb);
        Positive(nameof(StoreWatchIntervalMs), StoreWatchIntervalMs);
        Positive(nameof(MaxTcpConnections), MaxTcpConnections);
        Positive(nameof(MaxTcpConnectionsPerAddress), MaxTcpConnectionsPerAddress);
        Positive(nameof(TlsHandshakeTimeoutMs), TlsHandshakeTimeoutMs);
        Positive(nameof(HelloTimeoutMs), HelloTimeoutMs);
        Positive(nameof(VerifyTimeoutMs), VerifyTimeoutMs);
        Positive(nameof(PongTimeoutMs), PongTimeoutMs);
        Positive(nameof(OutboxCapacity), OutboxCapacity);
        Positive(nameof(ChannelSwitchWindowMs), ChannelSwitchWindowMs);
        Positive(nameof(KeepAliveIntervalMs), KeepAliveIntervalMs);
        Positive(nameof(KeepAliveTimeoutMs), KeepAliveTimeoutMs);
        Positive(nameof(MaxMessagesPerSecond), MaxMessagesPerSecond);
        Positive(nameof(MaxShotsPerSecond), MaxShotsPerSecond);
        Positive(nameof(MaxShotsPerRound), MaxShotsPerRound);
        Positive(nameof(StatsIntervalMs), StatsIntervalMs);
        Positive(nameof(ChannelMaxUnverifiedPerAddressPerSecond), ChannelMaxUnverifiedPerAddressPerSecond);

        static void Positive(string name, int value)
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(name, value, $"Ranked:{name} must be at least 1.");
            }
        }
    }
}
