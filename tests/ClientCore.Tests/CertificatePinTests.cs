using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class CertificatePinTests
{
    private static X509Certificate2 MakeCertificate(ECDsa key, string subject = "CN=localhost")
    {
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddHours(-1), now.AddDays(1));
    }

    [Fact]
    public void The_pin_is_the_sha256_of_the_public_key_info()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var cert = MakeCertificate(key);
        var expected = Convert.ToHexStringLower(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
        Assert.Equal(expected, CertificatePin.Compute(cert));
        Assert.Equal(64, CertificatePin.Compute(cert).Length);
    }

    [Fact]
    public void Certificates_with_the_same_key_share_a_pin_and_other_keys_differ()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var first = MakeCertificate(key, "CN=a");
        using var second = MakeCertificate(key, "CN=b");
        using var third = MakeCertificate(other);
        Assert.Equal(CertificatePin.Compute(first), CertificatePin.Compute(second));
        Assert.NotEqual(CertificatePin.Compute(first), CertificatePin.Compute(third));
    }

    [Fact]
    public void Matches_refuses_null_and_other_pins()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var cert = MakeCertificate(key);
        using var otherCert = MakeCertificate(other);
        var pin = CertificatePin.Compute(cert);
        Assert.True(CertificatePin.Matches(cert, pin));
        Assert.False(CertificatePin.Matches(null, pin));
        Assert.False(CertificatePin.Matches(otherCert, pin));
        Assert.False(CertificatePin.Matches(cert, ""));
        Assert.False(CertificatePin.Matches(cert, "abcd"));
    }
}
