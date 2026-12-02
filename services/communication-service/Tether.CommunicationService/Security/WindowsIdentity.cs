using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Security;

public sealed class WindowsIdentity : IDisposable
{
    private const string SubjectDn = "CN=Tether Windows Identity";
    private const string FriendlyName = "Tether Windows Identity";
    private const string StoreName = "My";
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    private readonly ITetherLogger _logger;
    private readonly X509Certificate2 _certificate;
    private readonly byte[] _spkiDer;
    private readonly string _fingerprint;

    public WindowsIdentity(ITetherLogger logger)
    {
        _logger = logger;
        _certificate = LoadOrCreate();
        _spkiDer = ExportSpki(_certificate);
        _fingerprint = ComputeFingerprint(_spkiDer);
        _logger.Info($"Tether Windows identity ready. Fingerprint={_fingerprint}");
    }

    // Test-only identity: ordinary unit tests must not depend on a physical TPM.
    // Production dependency injection uses the public constructor above, which is TPM-only.
    internal static WindowsIdentity CreateForTesting(ITetherLogger logger)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            new X500DistinguishedName("CN=Tether Windows Test Identity"),
            key,
            HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1));
        return new WindowsIdentity(logger, certificate);
    }

    internal WindowsIdentity(ITetherLogger logger, X509Certificate2 testCertificate)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _certificate = testCertificate ?? throw new ArgumentNullException(nameof(testCertificate));
        if (!_certificate.HasPrivateKey)
            throw new ArgumentException("Test identity certificate must contain a private key.", nameof(testCertificate));
        _spkiDer = ExportSpki(_certificate);
        _fingerprint = ComputeFingerprint(_spkiDer);
    }

    public X509Certificate2 Certificate => _certificate;
    public string Fingerprint => _fingerprint;
    public string DeviceId => _fingerprint;
    public string DeviceName => Environment.MachineName;
    public byte[] GetPublicKeySpkiDer() => _spkiDer;
    public string GetPublicKeySpkiBase64() => Convert.ToBase64String(_spkiDer);

    private X509Certificate2 LoadOrCreate()
    {
        // 1. Search all stores (CurrentUser, LocalMachine) for an existing valid cert.
        // User identity must be preserved so existing paired devices are not broken.
        var searchStores = new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine };
        foreach (var storeLocation in searchStores)
        {
            try
            {
                using var store = new X509Store(StoreName, storeLocation);
                store.Open(OpenFlags.ReadOnly);

                var existing = store.Certificates
                    .Find(X509FindType.FindBySubjectDistinguishedName, SubjectDn, validOnly: false)
                    .OfType<X509Certificate2>()
                    .FirstOrDefault(c => string.Equals(c.FriendlyName, FriendlyName, StringComparison.Ordinal) ||
                                         string.Equals(c.Subject, SubjectDn, StringComparison.OrdinalIgnoreCase));

                if (existing is { HasPrivateKey: true } && existing.NotAfter > DateTime.UtcNow.AddDays(30))
                {
                    if (CanSignWithPrivateKey(existing))
                    {
                        if (IsAdministrator() && storeLocation == StoreLocation.CurrentUser)
                        {
                            TryCleanDivergentMachineCerts(existing.Thumbprint);
                        }
                        return existing;
                    }

                    _logger.Warning($"Existing cert in {storeLocation} private key signing test failed.");
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Could not search identity cert in {storeLocation}: {ex.Message}");
            }
        }

        // 2. No valid identity found in any store. Generate a new TPM 2.0 CNG-backed key.
        var targetStoreLocation = IsAdministrator() ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
        var cngOptions = targetStoreLocation == StoreLocation.LocalMachine
            ? CngKeyCreationOptions.MachineKey | CngKeyCreationOptions.OverwriteExistingKey
            : CngKeyCreationOptions.OverwriteExistingKey;

        _logger.Warning($"Generating new Tether identity certificate (TPM 2.0 CNG ECDSA P-256, self-signed, 10y, Store={targetStoreLocation}).");

        var cngParams = new CngKeyCreationParameters
        {
            Provider = CngProvider.MicrosoftPlatformCryptoProvider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
            KeyCreationOptions = cngOptions
        };
        using var cngKey = CngKey.Create(CngAlgorithm.ECDsaP256, "TetherWindowsIdentity_TPM", cngParams);
        using var ecdsa = new ECDsaCng(cngKey);
        var req = new CertificateRequest(new X500DistinguishedName(SubjectDn), ecdsa, HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(ServerAuthOid) }, false));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName(Environment.MachineName);
        try { sanBuilder.AddDnsName($"{Environment.MachineName.ToLowerInvariant()}.local"); } catch { }
        sanBuilder.AddDnsName("localhost");
        try
        {
            foreach (var netIf in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                foreach (var address in netIf.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork
                        or System.Net.Sockets.AddressFamily.InterNetworkV6)
                        sanBuilder.AddIpAddress(address.Address);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"Could not enumerate network interfaces for cert SAN: {ex.Message}");
        }
        req.CertificateExtensions.Add(sanBuilder.Build());

        var persisted = req.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));

        try
        {
            using var store = new X509Store(StoreName, targetStoreLocation);
            store.Open(OpenFlags.ReadWrite);
            store.Add(persisted);
        }
        catch
        {
            persisted.Dispose();
            throw;
        }

        if (!CanSignWithPrivateKey(persisted))
        {
            persisted.Dispose();
            throw new CryptographicException("TPM-backed Windows identity failed its private-key signing self-test.");
        }

        return persisted;
    }

    private void TryCleanDivergentMachineCerts(string activeThumbprint)
    {
        try
        {
            using var store = new X509Store(StoreName, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            var mismatched = store.Certificates
                .Find(X509FindType.FindBySubjectDistinguishedName, SubjectDn, validOnly: false)
                .OfType<X509Certificate2>()
                .Where(c => !string.Equals(c.Thumbprint, activeThumbprint, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var stale in mismatched)
            {
                try { store.Remove(stale); } catch { }
            }
        }
        catch { }
    }

    private static bool CanSignWithPrivateKey(X509Certificate2 cert)
    {
        try
        {
            using var rsa = cert.GetRSAPrivateKey();
            if (rsa != null)
            {
                byte[] testData = new byte[] { 1, 2, 3, 4, 5 };
                byte[] sig = rsa.SignData(testData, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return sig != null && sig.Length > 0;
            }

            using var ec = cert.GetECDsaPrivateKey();
            if (ec != null)
            {
                byte[] testData = new byte[] { 1, 2, 3, 4, 5 };
                byte[] sig = ec.SignData(testData, HashAlgorithmName.SHA256);
                return sig != null && sig.Length > 0;
            }
        }
        catch { }

        return false;
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] ExportSpki(X509Certificate2 cert)
    {
        using var ec = cert.GetECDsaPublicKey();
        if (ec is not null) return ec.ExportSubjectPublicKeyInfo();

        using var rsa = cert.GetRSAPublicKey();
        if (rsa is not null) return rsa.ExportSubjectPublicKeyInfo();

        throw new InvalidOperationException("Unsupported identity key type in server certificate.");
    }

    private static string ComputeFingerprint(byte[] spkiDer)
    {
        var hash = SHA256.HashData(spkiDer);
        return string.Join(":", hash.Select(b => b.ToString("X2")));
    }

    public void Dispose() => _certificate.Dispose();
}
