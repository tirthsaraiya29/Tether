using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Tether.Shared.Security;

/// <summary>
/// Binds a self-signed TLS client certificate to the pinned device identity (SPKI) advertised
/// in the application handshake. Pinning trusts the key, not a CA chain.
/// </summary>
public static class TlsClientCertificateBinding
{
    public static bool IsValid(X509Certificate2? certificate, string expectedSpkiBase64)
    {
        if (certificate == null || string.IsNullOrWhiteSpace(expectedSpkiBase64))
        {
            return false;
        }

        DateTime now = DateTime.UtcNow;
        if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
        {
            return false;
        }

        try
        {
            string actualSpki = Convert.ToBase64String(certificate.PublicKey.ExportSubjectPublicKeyInfo());
            byte[] expected = Encoding.UTF8.GetBytes(expectedSpkiBase64);
            byte[] actual = Encoding.UTF8.GetBytes(actualSpki);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch
        {
            return false;
        }
    }
}
