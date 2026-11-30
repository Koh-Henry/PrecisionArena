using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace PrecisionArena.Server;

/// <summary>The server's DTLS identity: the WSS certificate and its ECDSA P-256 key, in BouncyCastle's types.</summary>
public sealed class ChannelCredentials
{
    private ChannelCredentials(AsymmetricKeyParameter privateKey, Certificate certificate)
    {
        PrivateKey = privateKey;
        Certificate = certificate;
    }

    internal AsymmetricKeyParameter PrivateKey { get; }

    internal Certificate Certificate { get; }

    public static ChannelCredentials FromCertificate(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        using var key = certificate.GetECDsaPrivateKey()
            ?? throw new ArgumentException("The channel needs an ECDSA P-256 key, and the certificate has none.", nameof(certificate));
        // Compare the curve's OID value: the friendly name differs by platform (nistP256 on Windows, ECDSA_P256 on Linux).
        var curveOid = key.ExportParameters(false).Curve.Oid?.Value;
        if (curveOid != ECCurve.NamedCurves.nistP256.Oid.Value)
        {
            throw new ArgumentException("The channel needs an ECDSA P-256 key.", nameof(certificate));
        }

        byte[] pkcs8;
        try
        {
            pkcs8 = key.ExportPkcs8PrivateKey();
        }
        catch (CryptographicException exception)
        {
            throw new ArgumentException("The private key can't be exported; load the PFX with X509KeyStorageFlags.Exportable.", nameof(certificate), exception);
        }

        var privateKey = PrivateKeyFactory.CreateKey(pkcs8);
        var chain = new Certificate([new BcTlsCertificate(new BcTlsCrypto(), certificate.RawData)]);
        return new ChannelCredentials(privateKey, chain);
    }
}
