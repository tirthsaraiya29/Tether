using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tether.LinuxDaemon.Config;
using Tether.Shared.Logging;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Security;

public sealed class LinuxIdentity : IHostIdentity, IDisposable
{
    private const string SubjectDn = "CN=Tether Linux Identity";
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    private readonly ITetherLogger _logger;
    private readonly LinuxDaemonConfig _config;
    private readonly X509Certificate2 _certificate;
    private readonly byte[] _spkiDer;
    private readonly string _fingerprint;
    private readonly byte[] _pqcSeedEnvelope;
    private readonly byte[] _pqcPublicKey;

    public LinuxIdentity(ITetherLogger logger, LinuxDaemonConfig config)
    {
        _logger = logger;
        _config = config;
        _certificate = LoadOrCreate();
        _spkiDer = ExportSpki(_certificate);
        _fingerprint = ComputeFingerprint(_spkiDer);
        _pqcSeedEnvelope = LoadOrCreatePqcSeedEnvelope();
        byte[] seed = UnsealPqcSeed();
        try { _pqcPublicKey = MlDsa87Signature.GetPublicKey(seed); }
        finally { CryptographicOperations.ZeroMemory(seed); }
        _logger.Info($"Tether Linux identity ready. Fingerprint={_fingerprint}");
    }

    /// <summary>
    /// Retires the legacy software sealing key only after BOTH the identity and trust
    /// key files have been verified to carry the T2LN (TPM2-sealed) format.
    /// </summary>
    public void RetireLegacySealingKeyIfMigrated()
    {
        if (_config.AllowSoftwareSealingForTests) return;
        string legacySealingKey = Path.Combine(_config.DataDir, "secret-sealing.key");
        if (!File.Exists(legacySealingKey)) return;

        string identityKey = Path.Combine(_config.DataDir, "identity.key");
        string trustKey = Path.Combine(_config.DataDir, BuildProfile.TrustKeyFileName);
        if (!HasT2LnMagic(identityKey) || !HasT2LnMagic(trustKey))
        {
            _logger.Warning("LinuxIdentity: Legacy sealing key retained because identity/trust keys are not both T2LN-sealed yet.");
            return;
        }

        try
        {
            byte[] rawIdentity = File.ReadAllBytes(identityKey);
            byte[] rawTrust = File.ReadAllBytes(trustKey);
            try
            {
                byte[] identityPwd = Tpm2LinuxSealer.UnsealSecret(rawIdentity, "tether-linux-identity");
                CryptographicOperations.ZeroMemory(identityPwd);
                byte[] trustMaster = Tpm2LinuxSealer.UnsealSecret(rawTrust, "tether-linux-trust");
                CryptographicOperations.ZeroMemory(trustMaster);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(rawIdentity);
                CryptographicOperations.ZeroMemory(rawTrust);
            }
            File.Delete(legacySealingKey);
            _logger.Info("LinuxIdentity: Retired legacy software-sealing key after verified T2LN migration.");
        }
        catch (Exception ex)
        {
            _logger.Warning($"LinuxIdentity: Legacy sealing key not retired; T2LN verification failed: {ex.Message}");
        }
    }

    private static bool HasT2LnMagic(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var info = new FileInfo(path);
            if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            using var stream = File.OpenRead(path);
            Span<byte> magic = stackalloc byte[4];
            return stream.Read(magic) == 4 && magic.SequenceEqual("T2LN"u8);
        }
        catch { return false; }
    }

    private static void WriteAtomicPrivateFile(string path, byte[] data)
    {
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory)) throw new IOException("Invalid identity storage path.");
        Directory.CreateDirectory(directory);
        if (File.Exists(path))
        {
            var existing = new FileInfo(path);
            if (existing.LinkTarget != null || (existing.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing to overwrite a symbolic link in identity storage.");
        }

        string tempPath = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (OperatingSystem.IsLinux())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(tempPath, options))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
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
        byte[] seed = UnsealPqcSeed();
        try { return MlDsa87Signature.Sign(seed, message); }
        finally { CryptographicOperations.ZeroMemory(seed); }
    }

    private byte[] UnsealPqcSeed() => Tpm2LinuxSealer.UnsealSecret(
        _pqcSeedEnvelope,
        "tether-linux-pqc-identity",
        Path.Combine(_config.DataDir, "secret-sealing.key"),
        _config.AllowSoftwareSealingForTests);

    private byte[] LoadOrCreatePqcSeedEnvelope()
    {
        string path = Path.Combine(_config.DataDir, "pqc-identity.seed");
        string sealingKeyPath = Path.Combine(_config.DataDir, "secret-sealing.key");
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            if (info.LinkTarget != null || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linux PQ identity seed is a symbolic link or reparse point; refusing to read it.");
            byte[] envelope = File.ReadAllBytes(path);
            byte[] seed = Array.Empty<byte>();
            try
            {
                seed = Tpm2LinuxSealer.UnsealSecret(
                    envelope, "tether-linux-pqc-identity", sealingKeyPath,
                    _config.AllowSoftwareSealingForTests);
                if (seed.Length != MlDsa87Signature.SeedSizeBytes)
                    throw new CryptographicException("Stored Linux ML-DSA-87 seed has an invalid length.");
                // Keep the sealed envelope, not the plaintext signing seed, in the identity object.
                return envelope;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(envelope);
                throw;
            }
            finally { CryptographicOperations.ZeroMemory(seed); }
        }

        byte[] freshSeed = MlDsa87Signature.GenerateSeed();
        byte[] sealedSeed = Array.Empty<byte>();
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            sealedSeed = Tpm2LinuxSealer.SealSecret(
                freshSeed, "tether-linux-pqc-identity", sealingKeyPath,
                _config.AllowSoftwareSealingForTests);
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(sealedSeed);
                stream.Flush(flushToDisk: true);
            }
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tempPath, path, overwrite: false);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            byte[] readBack = File.ReadAllBytes(path);
            try
            {
                byte[] verified = Tpm2LinuxSealer.UnsealSecret(
                    readBack, "tether-linux-pqc-identity", sealingKeyPath,
                    _config.AllowSoftwareSealingForTests);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(verified, freshSeed))
                        throw new CryptographicException("TPM-sealed ML-DSA-87 seed failed read-back verification.");
                }
                finally { CryptographicOperations.ZeroMemory(verified); }
            }
            finally { CryptographicOperations.ZeroMemory(readBack); }
            return (byte[])sealedSeed.Clone();
        }
        catch
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(freshSeed);
            CryptographicOperations.ZeroMemory(sealedSeed);
        }
    }

    private X509Certificate2 LoadOrCreate()
    {
        _config.EnsureDirectories();
        string certPath = Path.Combine(_config.DataDir, "identity.pfx");
        string keyFile = Path.Combine(_config.DataDir, "identity.key");

        if (File.Exists(certPath))
        {
            var certInfo = new FileInfo(certPath);
            if (certInfo.LinkTarget != null || (certInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Identity certificate must not be a symbolic link.");
            try
            {
                byte[]? pwdBytes = null;
                string pwd = "";
                if (File.Exists(keyFile))
                {
                    var keyInfo = new FileInfo(keyFile);
                    if (keyInfo.LinkTarget != null || (keyInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Identity key must not be a symbolic link.");
                    byte[] rawKey = File.ReadAllBytes(keyFile);
                    try
                    {
                        pwdBytes = Tpm2LinuxSealer.UnsealSecret(rawKey, "tether-linux-identity", Path.Combine(_config.DataDir, "secret-sealing.key"), _config.AllowSoftwareSealingForTests, allowLegacySoftwareUnseal: true);
                        if (rawKey.AsSpan(0, Math.Min(4, rawKey.Length)).SequenceEqual("S3LN"u8))
                        {
                            byte[] rewrapped = Tpm2LinuxSealer.SealSecret(pwdBytes, "tether-linux-identity", Path.Combine(_config.DataDir, "secret-sealing.key"), _config.AllowSoftwareSealingForTests);
                            try { WriteAtomicPrivateFile(keyFile, rewrapped); }
                            finally { CryptographicOperations.ZeroMemory(rewrapped); }
                        }
                        pwd = System.Text.Encoding.UTF8.GetString(pwdBytes);
                    }
                    catch (Exception ex)
                    {
                        throw new CryptographicException(
                            "Existing Linux identity password could not be unsealed; refusing to treat protected key material as a plaintext password.",
                            ex);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(rawKey);
                        if (pwdBytes != null) CryptographicOperations.ZeroMemory(pwdBytes);
                    }
                }
                var cert = X509CertificateLoader.LoadPkcs12FromFile(certPath, pwd, X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
                if (!cert.HasPrivateKey || cert.NotAfter <= DateTime.UtcNow.AddDays(30) || !CanSign(cert))
                {
                    cert.Dispose();
                    throw new CryptographicException("Existing identity certificate is expired, lacks a private key, or cannot sign. Automatic regeneration disabled to prevent invalidating paired mobile devices.");
                }
                _logger.Info($"Loaded existing identity certificate from {certPath}");
                return cert;
            }
            catch (Exception ex)
            {
                _logger.Error($"LinuxIdentity: Existing identity certificate at {certPath} failed to load: {ex.Message}. Refusing to silently overwrite pre-existing identity certificate.");
                throw new InvalidOperationException($"Identity certificate at {certPath} is unreadable or corrupted. Automatic regeneration disabled to prevent invalidating paired mobile devices.", ex);
            }
        }

        _logger.Info($"Generating new Tether Linux identity certificate (ECDSA P-256, self-signed, 10y) at {certPath}...");
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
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
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        sanBuilder.AddIpAddress(IPAddress.IPv6Loopback);

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    {
                        if (!IPAddress.IsLoopback(ip.Address))
                        {
                            sanBuilder.AddIpAddress(ip.Address);
                        }
                    }
                }
            }
        }
        catch { }

        req.CertificateExtensions.Add(sanBuilder.Build());

        DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddYears(10);

        var generatedCert = req.CreateSelfSigned(notBefore, notAfter);
        byte[] rawPassword = RandomNumberGenerator.GetBytes(32);
        string certPassword = Convert.ToBase64String(rawPassword);
        byte[] certPwdBytes = System.Text.Encoding.UTF8.GetBytes(certPassword);
        byte[] sealedPwd = Tpm2LinuxSealer.SealSecret(certPwdBytes, "tether-linux-identity", Path.Combine(_config.DataDir, "secret-sealing.key"), _config.AllowSoftwareSealingForTests);
        CryptographicOperations.ZeroMemory(rawPassword);
        CryptographicOperations.ZeroMemory(certPwdBytes);

        byte[] pfxBytes = generatedCert.Export(X509ContentType.Pfx, certPassword);

        try
        {
            WriteAtomicPrivateFile(certPath, pfxBytes);
            CryptographicOperations.ZeroMemory(pfxBytes);
            WriteAtomicPrivateFile(keyFile, sealedPwd);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfxBytes);
            CryptographicOperations.ZeroMemory(sealedPwd);
        }

        return X509CertificateLoader.LoadPkcs12FromFile(certPath, certPassword, X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);
    }

    private static bool CanSign(X509Certificate2 cert)
    {
        try
        {
            using var ecdsa = cert.GetECDsaPrivateKey();
            if (ecdsa == null) return false;
            byte[] test = "tether-sign-check"u8.ToArray();
            byte[] sig = ecdsa.SignData(test, HashAlgorithmName.SHA256);
            using var pub = cert.GetECDsaPublicKey();
            return pub != null && pub.VerifyData(test, sig, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    private static byte[] ExportSpki(X509Certificate2 cert)
    {
        using var ecdsa = cert.GetECDsaPublicKey()
            ?? throw new InvalidOperationException("Certificate does not possess an ECDSA public key.");
        return ecdsa.ExportSubjectPublicKeyInfo();
    }

    private static string ComputeFingerprint(byte[] spkiDer)
    {
        byte[] hash = SHA256.HashData(spkiDer);
        return string.Join(":", hash.Select(b => b.ToString("X2")));
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_pqcSeedEnvelope);
        CryptographicOperations.ZeroMemory(_pqcPublicKey);
        _certificate.Dispose();
    }
}
