using System;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using PrecisionArena.Protocol;
using CertificateRequest = Org.BouncyCastle.Tls.CertificateRequest;
using ProtocolVersion = Org.BouncyCastle.Tls.ProtocolVersion;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>The game's end of the round channel's DTLS handshake. The server is identified by its pinned key.</summary>
public static class ChannelDtlsClient
{
    /// <summary>Runs the handshake over <paramref name="transport"/>. Throws <see cref="ChannelPinMismatchException"/> when the key doesn't match.</summary>
    public static DtlsTransport Connect(DatagramTransport transport, string pin)
    {
        var authentication = new PinnedServerAuthentication(pin);
        try
        {
            return new DtlsClientProtocol().Connect(new RankedDtlsClient(authentication), transport);
        }
        catch (Exception exception) when (authentication.Mismatched)
        {
            throw new ChannelPinMismatchException(exception);
        }
    }

    private sealed class RankedDtlsClient : DefaultTlsClient
    {
        private readonly PinnedServerAuthentication _authentication;

        public RankedDtlsClient(PinnedServerAuthentication authentication)
            : base(new BcTlsCrypto())
        {
            _authentication = authentication;
        }

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

        protected override int[] GetSupportedCipherSuites() =>
        [
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
            CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        ];

        public override int GetHandshakeTimeoutMillis() => ChannelLimits.HandshakeTimeoutMs;

        public override int GetHandshakeResendTimeMillis() => ChannelLimits.HandshakeResendMs;

        public override TlsAuthentication GetAuthentication() => _authentication;
    }

    private sealed class PinnedServerAuthentication : TlsAuthentication
    {
        private readonly string _pin;

        public PinnedServerAuthentication(string pin)
        {
            _pin = pin;
        }

        public bool Mismatched { get; private set; }

        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            var encoded = serverCertificate.Certificate.GetCertificateAt(0).GetEncoded();
            using var presented = X509CertificateLoader.LoadCertificate(encoded);
            if (!CertificatePin.Matches(presented, _pin))
            {
                Mismatched = true;
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
        }

        public TlsCredentials? GetClientCredentials(CertificateRequest certificateRequest) => null;
    }
}
