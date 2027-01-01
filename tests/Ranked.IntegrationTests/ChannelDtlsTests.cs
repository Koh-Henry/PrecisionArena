using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;
using X509CertRequest = System.Security.Cryptography.X509Certificates.CertificateRequest;
using BcCertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;

namespace PrecisionArena.Ranked.IntegrationTests;

public class ChannelDtlsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private sealed record Pair(Task<DtlsTransport> Server, Task<DtlsTransport> Client);

    private static Pair Handshake(DatagramTransport client, DatagramTransport server, ChannelCredentials credentials, string pin) =>
        new(
            Task.Run(() => ChannelDtlsServer.Accept(credentials, server, null)),
            Task.Run(() => ChannelDtlsClient.Connect(client, pin)));

    private static async Task<(DtlsTransport Client, DtlsTransport Server)> Connected(Func<int, bool>? drop = null)
    {
        using var certificate = TestCertificates.CreateServer();
        var (client, server) = DatagramPipe.Create(drop);
        var pair = Handshake(client, server, ChannelCredentials.FromCertificate(certificate), CertificatePin.Compute(certificate));
        return (await pair.Client.WaitAsync(Patience), await pair.Server.WaitAsync(Patience));
    }

    private static byte[] Receive(DtlsTransport transport)
    {
        var buffer = new byte[2000];
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < Patience)
        {
            var count = transport.Receive(buffer, 0, buffer.Length, 100);
            if (count >= 0)
            {
                return buffer.AsSpan(0, count).ToArray();
            }
        }

        throw new TimeoutException("No record arrived.");
    }

    [Fact]
    public async Task The_handshake_completes_and_records_flow_both_ways()
    {
        var (client, server) = await Connected();

        var up = new byte[100];
        var down = new byte[100];
        RandomNumberGenerator.Fill(up);
        RandomNumberGenerator.Fill(down);

        client.Send(up, 0, up.Length);
        Assert.Equal(up, Receive(server));
        server.Send(down, 0, down.Length);
        Assert.Equal(down, Receive(client));
    }

    [Fact]
    public async Task A_wrong_pin_fails_the_handshake_as_a_pin_mismatch()
    {
        using var certificate = TestCertificates.CreateServer();
        using var other = TestCertificates.CreateServer();
        var (client, server) = DatagramPipe.Create();

        var pair = Handshake(client, server, ChannelCredentials.FromCertificate(certificate), CertificatePin.Compute(other));

        await Assert.ThrowsAsync<ChannelPinMismatchException>(() => pair.Client.WaitAsync(Patience));
        var alert = await Assert.ThrowsAsync<TlsFatalAlertReceived>(() => pair.Server.WaitAsync(Patience));
        Assert.Equal(AlertDescription.bad_certificate, alert.AlertDescription);
    }

    /// <summary>A client that trusts any certificate and offers whatever the test says, to probe what the server refuses.</summary>
    private sealed class OfferingClient : DefaultTlsClient
    {
        private readonly ProtocolVersion[] _versions;
        private readonly int[] _suites;

        public OfferingClient(ProtocolVersion[] versions, int[] suites)
            : base(new BcTlsCrypto())
        {
            _versions = versions;
            _suites = suites;
        }

        protected override ProtocolVersion[] GetSupportedVersions() => _versions;

        protected override int[] GetSupportedCipherSuites() => _suites;

        public override int GetHandshakeTimeoutMillis() => 5000;

        public override TlsAuthentication GetAuthentication() => new TrustingAuthentication();
    }

    private sealed class TrustingAuthentication : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
        }

        public TlsCredentials? GetClientCredentials(BcCertificateRequest certificateRequest) => null;
    }

    private static async Task AssertServerRefuses(OfferingClient offering, short expectedAlert)
    {
        using var certificate = TestCertificates.CreateServer();
        var (client, server) = DatagramPipe.Create();
        var credentials = ChannelCredentials.FromCertificate(certificate);

        var accepted = Task.Run(() => ChannelDtlsServer.Accept(credentials, server, null));
        var connected = Task.Run(() => new DtlsClientProtocol().Connect(offering, client));

        var sent = await Assert.ThrowsAsync<TlsFatalAlert>(() => accepted.WaitAsync(Patience));
        var received = await Assert.ThrowsAsync<TlsFatalAlertReceived>(() => connected.WaitAsync(Patience));
        Assert.Equal(expectedAlert, sent.AlertDescription);
        Assert.Equal(expectedAlert, received.AlertDescription);
    }

    [Fact]
    public Task A_client_offering_only_dtls_1_0_is_refused() =>
        AssertServerRefuses(new OfferingClient(
            ProtocolVersion.DTLSv10.Only(),
            [CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256]), AlertDescription.protocol_version);

    [Fact]
    public Task A_client_offering_no_allowed_cipher_suite_is_refused() =>
        AssertServerRefuses(new OfferingClient(
            ProtocolVersion.DTLSv12.Only(),
            [CipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256]), AlertDescription.handshake_failure);

    [Fact]
    public async Task The_handshake_survives_a_lost_flight()
    {
        var clock = Stopwatch.StartNew();

        var (client, server) = await Connected(drop: i => i == 1);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"Handshake took {clock.Elapsed}.");
        client.Send(new byte[] { 1 }, 0, 1);
        Assert.Equal(new byte[] { 1 }, Receive(server));
    }

    [Fact]
    public async Task One_thread_sending_while_another_receives_loses_nothing()
    {
        const int Count = 10_000;
        var (client, server) = await Connected();

        Task Send(DtlsTransport from) => Task.Run(() =>
        {
            var record = new byte[4];
            for (var i = 0; i < Count; i++)
            {
                BitConverter.TryWriteBytes(record, i);
                from.Send(record, 0, record.Length);
            }
        });

        Task<HashSet<int>> Drain(DtlsTransport from) => Task.Run(() =>
        {
            var seen = new HashSet<int>();
            var buffer = new byte[2000];
            var deadline = Stopwatch.StartNew();
            while (seen.Count < Count && deadline.Elapsed < TimeSpan.FromSeconds(60))
            {
                var length = from.Receive(buffer, 0, buffer.Length, 100);
                if (length == 4)
                {
                    seen.Add(BitConverter.ToInt32(buffer, 0));
                }
            }

            return seen;
        });

        var serverSeen = Drain(server);
        var clientSeen = Drain(client);
        await Task.WhenAll(Send(client), Send(server));

        Assert.Equal(Count, (await serverSeen).Count);
        Assert.Equal(Count, (await clientSeen).Count);
    }

    [Theory]
    [InlineData("rsa2048")]
    [InlineData("p384")]
    public void Credentials_refuse_a_key_that_is_not_ecdsa_p256(string kind)
    {
        var now = DateTimeOffset.UtcNow;
        using RSA? rsa = kind == "rsa2048" ? RSA.Create(2048) : null;
        using ECDsa? ecdsa = kind == "p384" ? ECDsa.Create(ECCurve.NamedCurves.nistP384) : null;
        var request = rsa is not null
            ? new X509CertRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new X509CertRequest("CN=localhost", ecdsa!, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(now.AddHours(-1), now.AddDays(1));

        var error = Assert.Throws<ArgumentException>(() => ChannelCredentials.FromCertificate(certificate));

        Assert.Contains("ECDSA P-256", error.Message);
    }
}
