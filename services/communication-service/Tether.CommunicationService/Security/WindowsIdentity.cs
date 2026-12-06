using System;
using System.Linq;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Security;

public sealed class WindowsIdentity : IHostIdentity, IDisposable
{
    private const string SubjectDn = "CN=Tether Windows Identity";
    private const string FriendlyName = "Tether Windows Identity";
    private const string StoreName = "My";
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    private readonly ITetherLogger _logger;
    private readonly X509Certificate2 _certificate;
    private readonly byte[] _spkiDer;
    private readonly string _fingerprint;
    private readonly byte[] _pqcSeedEnvelope;
    private readonly Func<byte[], byte[]> _unwrapPqcSeed;
    private readonly byte[] _pqcPublicKey;

    public WindowsIdentity(ITetherLogger logger)
    {
        _logger = logger;
        _certificate = LoadOrCreate();
        _spkiDer = ExportSpki(_certificate);
        _fingerprint = ComputeFingerprint(_spkiDer);
        _pqcSeedEnvelope = LoadOrCreatePqcSeedEnvelope();
        _unwrapPqcSeed = WindowsTpmCng.UnwrapPqcIdentitySeed;
        byte[] seed = _unwrapPqcSeed(_pqcSeedEnvelope);
        try { _pqcPublicKey = MlDsa87Signature.GetPublicKey(seed); }
        finally { CryptographicOperations.ZeroMemory(seed); }
        _logger.Info($"Tether Windows identity ready. Fingerprint={_fingerprint}; PQ identity=ML-DSA-87.");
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
        byte[] seed = MlDsa87Signature.GenerateSeed();
        _pqcSeedEnvelope = seed; // Test-only in-memory envelope; production always uses TPM wrapping.
        _unwrapPqcSeed = static blob => (byte[])blob.Clone();
        _pqcPublicKey = MlDsa87Signature.GetPublicKey(seed);
    }

    public X509Certificate2 Certificate => _certificate;
    public string Fingerprint => _fingerprint;
    public string DeviceId => _fingerprint;
    public string DeviceName => Environment.MachineName;
    public byte[] GetPublicKeySpkiDer() => _spkiDer;
    public string GetPublicKeySpkiBase64() => Convert.ToBase64String(_spkiDer);
    public byte[] GetPqcPublicKeyBytes() => (byte[])_pqcPublicKey.Clone();
    public byte[] SignPqc(byte[] message)
    {
        ArgumentNullException.ThrowIfNull(message);
        byte[] seed = _unwrapPqcSeed(_pqcSeedEnvelope);
        try { return MlDsa87Signature.Sign(seed, message); }
        finally { CryptographicOperations.ZeroMemory(seed); }
    }

    private static byte[] LoadOrCreatePqcSeedEnvelope()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Tether");
        Directory.CreateDirectory(directory);
        var directoryInfo = new DirectoryInfo(directory);
        if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Tether identity directory is a reparse point; refusing PQ identity storage.");

        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var directorySecurity = new DirectorySecurity();
        directorySecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        directorySecurity.SetOwner(systemSid);
        directorySecurity.AddAccessRule(new FileSystemAccessRule(
            systemSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        directorySecurity.AddAccessRule(new FileSystemAccessRule(
            adminsSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        directoryInfo.SetAccessControl(directorySecurity);

        string path = Path.Combine(directory, "pqc-identity.seed");
        if (File.Exists(path))
        {
            var fileInfo = new FileInfo(path);
            if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Tether PQ identity seed is a reparse point; refusing to read it.");
            EnsurePqcSeedFileAcl(path, systemSid, adminsSid);
            byte[] wrapped = File.ReadAllBytes(path);
            byte[] seed = Array.Empty<byte>();
            try
            {
                seed = WindowsTpmCng.UnwrapPqcIdentitySeed(wrapped);
                if (seed.Length != MlDsa87Signature.SeedSizeBytes)
                    throw new CryptographicException("Stored ML-DSA-87 seed has an invalid length.");
                // Keep only the TPM-wrapped envelope in the long-lived identity object.
                return wrapped;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(wrapped);
                throw;
            }
            finally { CryptographicOperations.ZeroMemory(seed); }
        }

        byte[] freshSeed = MlDsa87Signature.GenerateSeed();
        byte[] envelope = Array.Empty<byte>();
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            envelope = WindowsTpmCng.WrapPqcIdentitySeed(freshSeed);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(envelope);
                stream.Flush(flushToDisk: true);
            }
            EnsurePqcSeedFileAcl(tempPath, systemSid, adminsSid);
            File.Move(tempPath, path, overwrite: false);
            EnsurePqcSeedFileAcl(path, systemSid, adminsSid);

            byte[] readBack = File.ReadAllBytes(path);
            try
            {
                byte[] verified = WindowsTpmCng.UnwrapPqcIdentitySeed(readBack);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(verified, freshSeed))
                        throw new CryptographicException("TPM-wrapped ML-DSA-87 seed failed read-back verification.");
                }
                finally { CryptographicOperations.ZeroMemory(verified); }
            }
            finally { CryptographicOperations.ZeroMemory(readBack); }
            return (byte[])envelope.Clone();
        }
        catch
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(freshSeed);
            CryptographicOperations.ZeroMemory(envelope);
        }
    }

    private static void EnsurePqcSeedFileAcl(string path, SecurityIdentifier systemSid, SecurityIdentifier adminsSid)
    {
        var info = new FileInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Tether PQ identity seed is a reparse point.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(systemSid);
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(security);
        var verified = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (!verified.AreAccessRulesProtected ||
            !systemSid.Equals(verified.GetOwner(typeof(SecurityIdentifier))) ||
            verified.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                    !rule.IdentityReference.Equals(systemSid) && !rule.IdentityReference.Equals(adminsSid)))
            throw new UnauthorizedAccessException("Tether PQ identity seed ACL verification failed.");
    }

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

                var existingCandidates = store.Certificates
                    .Find(X509FindType.FindBySubjectDistinguishedName, SubjectDn, validOnly: false)
                    .OfType<X509Certificate2>()
                    .Where(c => string.Equals(c.FriendlyName, FriendlyName, StringComparison.Ordinal) ||
                                string.Equals(c.Subject, SubjectDn, StringComparison.OrdinalIgnoreCase))
                    .Where(c => c.HasPrivateKey && c.NotAfter > DateTime.UtcNow.AddDays(30))
                    .OrderByDescending(c => c.NotBefore)
                    .ToArray();

                foreach (var existing in existingCandidates)
                {
                    if (CanSignWithPrivateKey(existing, out string failureReason))
                    {
                        if (IsAdministrator())
                            TryCleanDivergentMachineCerts(existing.Thumbprint);
                        return existing;
                    }

                    _logger.Warning($"Existing cert in {storeLocation} private key signing test failed: {failureReason}");
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Could not search identity cert in {storeLocation}: {ex.Message}");
            }
        }

        // 2. No valid identity found in any store. Generate a new TPM 2.0 CNG-backed key.
        var targetStoreLocation = IsAdministrator() ? StoreLocation.LocalMachine : StoreLocation.CurrentUser;
        // Never overwrite a key that may still back an existing certificate. A fresh,
        // uniquely named TPM key lets us validate the replacement before changing the store.
        string keyName = $"TetherWindowsIdentity_TPM_{Guid.NewGuid():N}";
        var cngOptions = targetStoreLocation == StoreLocation.LocalMachine
            ? CngKeyCreationOptions.MachineKey
            : CngKeyCreationOptions.None;

        _logger.Warning($"Generating new Tether identity certificate (TPM 2.0 CNG ECDSA P-256, self-signed, 10y, Store={targetStoreLocation}).");

        try
        {
        _logger.Info("Windows identity provisioning stage: creating TPM CNG ECDSA key.");
        var cngParams = new CngKeyCreationParameters
        {
            Provider = CngProvider.MicrosoftPlatformCryptoProvider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
            KeyCreationOptions = cngOptions
        };
        using var cngKey = CngKey.Create(CngAlgorithm.ECDsaP256, keyName, cngParams);
        _logger.Info("Windows identity provisioning stage: TPM CNG ECDSA key created.");
        if (targetStoreLocation == StoreLocation.LocalMachine)
        {
            _logger.Info("Windows identity provisioning stage: applying LocalMachine TPM key ACL.");
            SetMachineIdentityKeyAcl(cngKey);
            _logger.Info("Windows identity provisioning stage: LocalMachine TPM key ACL verified.");
        }
        using var ecdsa = new ECDsaCng(cngKey);
        _logger.Info("Windows identity provisioning stage: constructing certificate request.");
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

        _logger.Info("Windows identity provisioning stage: creating self-signed certificate.");
        var persisted = req.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));

        try
        {
            // Prove the TPM key works before making the certificate visible in the store.
            _logger.Info("Windows identity provisioning stage: validating new certificate private-key signature.");
            if (!CanSignWithPrivateKey(persisted, out string signingFailureReason))
                throw new CryptographicException(
                    $"TPM-backed Windows identity failed its private-key signing self-test: {signingFailureReason}");

            _logger.Info($"Windows identity provisioning stage: opening {targetStoreLocation} certificate store.");
            using var store = new X509Store(StoreName, targetStoreLocation);
            store.Open(OpenFlags.ReadWrite);
            store.Add(persisted);
            _logger.Info("Windows identity provisioning stage: replacement certificate installed.");

            if (IsAdministrator())
                TryCleanDivergentMachineCerts(persisted.Thumbprint);

            return persisted;
        }
        catch
        {
            persisted.Dispose();
            throw;
        }
        }
        catch (Exception ex)
        {
            // This is intentionally written to the same ProgramData logger as the
            // provisioning progress messages; SCM otherwise reduces this to error 1064.
            _logger.Error($"Windows identity provisioning failed before certificate installation: {ex}", ex);
            throw;
        }
    }

    private void TryCleanDivergentMachineCerts(string activeThumbprint)
    {
        foreach (StoreLocation location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            try
            {
                using var store = new X509Store(StoreName, location);
                store.Open(OpenFlags.ReadWrite);
                var mismatched = store.Certificates
                    .Find(X509FindType.FindBySubjectDistinguishedName, SubjectDn, validOnly: false)
                    .OfType<X509Certificate2>()
                    .Where(c => !string.Equals(c.Thumbprint, activeThumbprint, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var stale in mismatched)
                {
                    try { store.Remove(stale); }
                    catch (Exception ex)
                    {
                        _logger.Warning($"Could not remove stale Tether identity certificate from {location}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warning($"Could not inspect Tether identity certificates in {location}: {ex.Message}");
            }
        }
    }

    private static bool CanSignWithPrivateKey(
        X509Certificate2 cert,
        out string failureReason)
    {
        try
        {
            // Existing certificates are reusable only when their private key is backed by
            // the Microsoft Platform Crypto Provider and explicitly non-exportable.
            // A working software KSP key is not an acceptable production identity.
            using var ec = cert.GetECDsaPrivateKey();
            if (ec is not ECDsaCng cng)
                throw new CryptographicException("The certificate private key is not exposed by the CNG ECDSA provider.");

            CngKey key = cng.Key;
            if (!CngProvider.MicrosoftPlatformCryptoProvider.Equals(key.Provider))
                throw new CryptographicException($"The certificate key provider is '{key.Provider}', not the Microsoft Platform Crypto Provider.");
            if (key.ExportPolicy != CngExportPolicies.None)
                throw new CryptographicException($"The TPM identity key has an unsafe export policy: {key.ExportPolicy}.");

            // Existing key ACLs are not modified through a signing handle. If the
            // service cannot use an old key, retain it untouched and provision a fresh key.
            byte[] testData = "TETHER-TPM-IDENTITY-SELF-TEST-v1"u8.ToArray();
            byte[]? signature = null;
            try
            {
                signature = ec.SignData(testData, HashAlgorithmName.SHA256);
                using var publicKey = cert.GetECDsaPublicKey()
                    ?? throw new CryptographicException("The certificate public key is not ECDSA.");
                if (!publicKey.VerifyData(testData, signature, HashAlgorithmName.SHA256))
                    throw new CryptographicException("The existing certificate signing self-test produced an invalid signature.");
                failureReason = string.Empty;
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(testData);
                if (signature != null) CryptographicOperations.ZeroMemory(signature);
            }
        }
        catch (Exception ex)
        {
            failureReason = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static void SetMachineIdentityKeyAcl(CngKey key)
    {
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var dacl = new RawAcl(GenericAcl.AclRevision, 2);
        dacl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.FullControl, systemSid, isCallback: false, opaque: null));
        dacl.InsertAce(1, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.FullControl, adminsSid, isCallback: false, opaque: null));
        var descriptor = new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative,
            systemSid, null, null, dacl);
        byte[] descriptorBytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(descriptorBytes, 0);
        try
        {
            key.SetProperty(new CngProperty("Security Descr", descriptorBytes, CngPropertyOptions.Persist));
            byte[] readBack = key.GetProperty("Security Descr", CngPropertyOptions.None).GetValue()
                ?? throw new CryptographicException("TPM identity key security descriptor could not be read back.");
            try
            {
                var verified = new RawSecurityDescriptor(readBack, 0);
                if (verified.DiscretionaryAcl == null ||
                    !verified.DiscretionaryAcl.Cast<GenericAce>().OfType<CommonAce>().Any(
                        ace => ace.AceQualifier == AceQualifier.AccessAllowed &&
                            ace.SecurityIdentifier.Equals(systemSid)) ||
                    !verified.DiscretionaryAcl.Cast<GenericAce>().OfType<CommonAce>().Any(
                        ace => ace.AceQualifier == AceQualifier.AccessAllowed &&
                            ace.SecurityIdentifier.Equals(adminsSid)) ||
                    verified.DiscretionaryAcl.Cast<GenericAce>().OfType<CommonAce>().Any(
                        ace => ace.AceQualifier == AceQualifier.AccessAllowed &&
                            !ace.SecurityIdentifier.Equals(systemSid) &&
                            !ace.SecurityIdentifier.Equals(adminsSid)))
                    throw new UnauthorizedAccessException("TPM identity key ACL verification failed.");
            }
            finally { CryptographicOperations.ZeroMemory(readBack); }
        }
        finally { CryptographicOperations.ZeroMemory(descriptorBytes); }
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

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_pqcSeedEnvelope);
        CryptographicOperations.ZeroMemory(_pqcPublicKey);
        _certificate.Dispose();
    }
}
