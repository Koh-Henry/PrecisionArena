using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using PrecisionArena.Protocol;
using ProtocolVersion = Org.BouncyCastle.Tls.ProtocolVersion;

namespace PrecisionArena.Server;

/// <summary>The server's end of the round channel's DTLS handshake.</summary>
public static class ChannelDtlsServer
{
    /// <summary>
    /// Runs the handshake over <paramref name="transport"/>. When <paramref name="request"/> is null the protocol runs the
    /// cookie exchange itself; otherwise it continues one a <see cref="DtlsVerifier"/> already verified.
    /// </summary>
    public static DtlsTransport Accept(ChannelCredentials credentials, DatagramTransport transport, DtlsRequest? request) =>
        new DtlsServerProtocol().Accept(new RankedDtlsServer(credentials), transport, request);

    /// <summary>Verifies cookies before any handshake state is kept. Share one between all datagrams from unknown addresses.</summary>
    public static DtlsVerifier CreateVerifier() => new(new BcTlsCrypto());

    private sealed class RankedDtlsServer : DefaultTlsServer
    {
        private readonly ChannelCredentials _credentials;

        public RankedDtlsServer(ChannelCredentials credentials)
            : base(new BcTlsCrypto())
        {
            _credentials = credentials;
        }

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

        protected override int[] GetSupportedCipherSuites() =>
        [
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        ];

        public override int GetHandshakeTimeoutMillis() => ChannelLimits.HandshakeTimeoutMs;

        public override int GetHandshakeResendTimeMillis() => ChannelLimits.HandshakeResendMs;

        protected override TlsCredentialedSigner GetECDsaSignerCredentials() =>
            new BcDefaultTlsCredentialedSigner(
                new TlsCryptoParameters(m_context),
                (BcTlsCrypto)Crypto,
                _credentials.PrivateKey,
                _credentials.Certificate,
                new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa));
    }
}
