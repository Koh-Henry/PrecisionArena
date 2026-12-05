using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PrecisionArena.ClientCore;

/// <summary>Identifies the ranked server by its public key, so a self-signed certificate is enough.</summary>
public static class CertificatePin
{
    /// <summary>Lowercase hex SHA-256 of the certificate's SubjectPublicKeyInfo.</summary>
    public static string Compute(X509Certificate2 certificate) =>
        Convert.ToHexStringLower(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    public static bool Matches(X509Certificate? presented, string expectedPin)
    {
        if (presented is null)
        {
            return false;
        }

        using var certificate = new X509Certificate2(presented);
        var actual = Encoding.ASCII.GetBytes(Compute(certificate));
        var expected = Encoding.ASCII.GetBytes(expectedPin);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
