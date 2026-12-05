using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class TransportTests
{
    private const ulong Player = 76561198000000001;

    private sealed class SystemClock : ISessionClock
    {
        public long NowMicroseconds => System.Diagnostics.Stopwatch.GetTimestamp() * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;
    }

    private static RankedConnection NewConnection()
    {
        var clock = new SystemClock();
        return new RankedConnection(new WebSocketRankedTransport(clock), clock);
    }

    [Fact]
    public async Task Signing_in_over_TLS_with_the_right_pin_reaches_Ready()
    {
        await using var server = await TestServer.StartAsync();
        using var connection = NewConnection();
        var identity = new FakeSteamIdentity(Player);

        var welcome = await connection.SignInAsync(server.Endpoint, identity, "transport-tests", "none", default);

        Assert.Equal(Player, welcome.SteamId);
        Assert.Equal(RankedConnectionState.Ready, connection.State);
        Assert.Equal(1, server.Verifier.Calls);
        Assert.Equal(0, identity.CancelCalls);
    }

    [Fact]
    public async Task A_wrong_pin_never_reaches_the_server()
    {
        await using var server = await TestServer.StartAsync();
        using var connection = NewConnection();
        var identity = new FakeSteamIdentity(Player);
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=other", otherKey, HashAlgorithmName.SHA256);
        using var other = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        var wrong = server.Endpoint with { CertificatePin = CertificatePin.Compute(other) };

        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(wrong, identity, "transport-tests", "none", default));

        Assert.Equal(RankedSignInException.ConnectionFailed, failure.Code);
        Assert.Equal(0, server.Verifier.Calls);
        Assert.Equal(RankedConnectionState.Closed, connection.State);
        Assert.Equal(1, identity.CancelCalls);
    }

    [Fact]
    public async Task Pings_are_answered_while_nobody_pumps()
    {
        await using var server = await TestServer.StartAsync();
        using var connection = NewConnection();
        await connection.SignInAsync(server.Endpoint, new FakeSteamIdentity(Player), "transport-tests", "none", default);

        // The server drops a client that misses its pong deadline (3 s), so Ready after 4 s proves the network task answered.
        await Task.Delay(TimeSpan.FromSeconds(4));

        // The pings were answered and never queued. The channel offer waits for the session, which ignores it over WSS.
        Assert.Equal(RankedConnectionState.Ready, connection.State);
        Assert.True(connection.TryDequeue(out var queued, out _));
        Assert.IsType<ChannelOfferMessage>(queued);
        Assert.False(connection.TryDequeue(out _, out _));
    }
}
