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
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(ServerAuthOid) }, false));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));

        // Add Subject Alternative Names for Hostname and Network IP addresses
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName(Environment.MachineName);
        try
        {
            sanBuilder.AddDnsName($"{Environment.MachineName.ToLowerInvariant()}.local");
        }
        catch { }
        sanBuilder.AddDnsName("localhost");
        try
        {
            foreach (var netIf in NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up))
            {
                foreach (var u in netIf.GetIPProperties().UnicastAddresses)
                {
                    sanBuilder.AddIpAddress(u.Address);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"Could not enumerate network interfaces for cert SAN: {ex.Message}");
        }
        req.CertificateExtensions.Add(sanBuilder.Build());

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddYears(10);

        // Private key remains non-exportable inside the TPM 2.0; never export PFX to memory or disk.
        var persisted = req.CreateSelfSigned(notBefore, notAfter);

        try { persisted.FriendlyName = FriendlyName; } catch { }
        try
        {
            using var store = new X509Store(StoreName, targetStoreLocation);
            store.Open(OpenFlags.ReadWrite);
            store.Add(persisted);
        }
        catch (Exception ex)
        {
            _logger.Warning($"Could not persist identity cert to {targetStoreLocation}: {ex.Message}");
        }

        if (CanSignWithPrivateKey(persisted))
        {
            return persisted;
        }

        _logger.Error("Failed loading/creating identity cert in certificate stores. Creating ephemeral identity cert.");

        using var fallbackRsa = RSA.Create(2048);
        var fallbackReq = new CertificateRequest(new X500DistinguishedName(SubjectDn), fallbackRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        fallbackReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        fallbackReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        fallbackReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(ServerAuthOid) }, false));
        fallbackReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(fallbackReq.PublicKey, false));

        var fallbackSan = new SubjectAlternativeNameBuilder();
        fallbackSan.AddDnsName(Environment.MachineName);
        fallbackSan.AddDnsName("localhost");
        fallbackReq.CertificateExtensions.Add(fallbackSan.Build());

        using var selfSigned = fallbackReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        string fallbackPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        byte[] ephemeralPfx = selfSigned.Export(X509ContentType.Pfx, fallbackPassword);

#pragma warning disable SYSLIB0057
        return new X509Certificate2(ephemeralPfx, fallbackPassword, X509KeyStorageFlags.EphemeralKeySet);
#pragma warning restore SYSLIB0057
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
