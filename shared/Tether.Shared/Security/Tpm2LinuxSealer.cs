using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Tether.Shared.Security;

/// <summary>
/// Production Linux secret sealing requires systemd-creds with TPM 2.0. Legacy host-file-key
/// envelopes may be read only during migration on a TPM-equipped host and are re-sealed with
/// TPM2. Software sealing is exposed solely for tests through an explicit non-serializable flag.
/// </summary>
public static class Tpm2LinuxSealer
{
    private static readonly byte[] TpmMagic = "T2LN"u8.ToArray();
    private static readonly byte[] HostFileMagic = "S3LN"u8.ToArray();
    // systemd-creds credential header UUIDs for TPM2-only key modes. Host-keyed,
    // host+TPM2, and null-key blobs are intentionally not accepted.
    private static readonly byte[][] Tpm2OnlyCredentialKeyIds =
    {
        new byte[] { 0x0c, 0x7c, 0xc0, 0x7b, 0x11, 0x76, 0x45, 0x91, 0x9c, 0x4b, 0x0b, 0xea, 0x08, 0xbc, 0x20, 0xfe },
        new byte[] { 0xfa, 0xf7, 0xeb, 0x93, 0x41, 0xe3, 0x41, 0x2c, 0xa1, 0xa4, 0x36, 0xf9, 0x5a, 0x29, 0x36, 0x2f },
        new byte[] { 0xd4, 0x06, 0x2d, 0xfb, 0x71, 0xad, 0x4c, 0x86, 0x80, 0x4b, 0x40, 0xef, 0x11, 0x80, 0xf1, 0xfc },
        new byte[] { 0x5e, 0x2d, 0x5c, 0x76, 0x03, 0x72, 0x4e, 0xaf, 0x84, 0x3c, 0x6f, 0xb5, 0xf6, 0x40, 0x98, 0xf5 }
    };
    private static readonly object KeyFileGate = new();
    private static readonly string SystemdCredsPath = ResolveSystemdCredsPath();

    private static string ResolveSystemdCredsPath()
    {
        foreach (string candidate in new[] { "/usr/bin/systemd-creds", "/bin/systemd-creds" })
        {
            if (OperatingSystem.IsLinux() && File.Exists(candidate)) return candidate;
        }
        return "/usr/bin/systemd-creds";
    }

    public static void EnsureTpm2Available()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("TPM 2.0 systemd-creds sealing is supported only on Linux.");
        EnsureSystemdCredsTpm2Version();
        byte[] probe = RandomNumberGenerator.GetBytes(32);
        byte[]? sealedProbe = null;
        byte[]? recovered = null;
        try
        {
            sealedProbe = SealSecret(probe, "tether-tpm2-health-check");
            recovered = UnsealSecret(sealedProbe, "tether-tpm2-health-check");
            if (!CryptographicOperations.FixedTimeEquals(probe, recovered))
                throw new CryptographicException("TPM 2.0 sealing self-test returned different plaintext.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(probe);
            if (sealedProbe != null) CryptographicOperations.ZeroMemory(sealedProbe);
            if (recovered != null) CryptographicOperations.ZeroMemory(recovered);
        }
    }

    public static byte[] SealSecret(byte[] plaintext, string label, string? fallbackKeyPath = null, bool allowSoftwareFallbackForTests = false)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        ValidateLabel(label);

        if (!allowSoftwareFallbackForTests && TrySealWithSystemdTpm2(plaintext, label, out byte[]? tpmBlob) && tpmBlob != null)
        {
            byte[] result = new byte[TpmMagic.Length + tpmBlob.Length];
            Buffer.BlockCopy(TpmMagic, 0, result, 0, TpmMagic.Length);
            Buffer.BlockCopy(tpmBlob, 0, result, TpmMagic.Length, tpmBlob.Length);
            CryptographicOperations.ZeroMemory(tpmBlob);
            return result;
        }

        if (!allowSoftwareFallbackForTests)
            throw new CryptographicException("TPM 2.0 sealing is required; software-key fallback is disabled.");

        byte[] key = LoadOrCreateFallbackKey(fallbackKeyPath);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plaintext.Length];
        byte[] aad = Encoding.UTF8.GetBytes("Tether-Linux-Secret-Seal-v2:" + label);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag, aad);

            byte[] result = new byte[HostFileMagic.Length + 12 + 16 + cipher.Length];
            Buffer.BlockCopy(HostFileMagic, 0, result, 0, HostFileMagic.Length);
            Buffer.BlockCopy(nonce, 0, result, HostFileMagic.Length, 12);
            Buffer.BlockCopy(tag, 0, result, HostFileMagic.Length + 12, 16);
            Buffer.BlockCopy(cipher, 0, result, HostFileMagic.Length + 28, cipher.Length);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(cipher);
            CryptographicOperations.ZeroMemory(aad);
        }
    }

    public static byte[] UnsealSecret(byte[] sealedBlob, string label, string? fallbackKeyPath = null, bool allowSoftwareFallbackForTests = false, bool allowLegacySoftwareUnseal = false)
    {
        ArgumentNullException.ThrowIfNull(sealedBlob);
        ValidateLabel(label);

        if (sealedBlob.Length > TpmMagic.Length && sealedBlob.AsSpan(0, TpmMagic.Length).SequenceEqual(TpmMagic))
        {
            byte[] credBytes = sealedBlob.AsSpan(TpmMagic.Length).ToArray();
            try
            {
                if (!IsTpm2OnlyCredential(credBytes))
                    throw new CryptographicException("TPM2-protected secret is not bound to a TPM2-only key; host-keyed or null-key blobs are rejected.");
                if (TryUnsealWithSystemdTpm2(credBytes, label, out byte[]? plain) && plain != null)
                    return plain;
                throw new CryptographicException("Failed to unseal TPM2-protected secret.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(credBytes);
            }
        }

        if (sealedBlob.Length > HostFileMagic.Length + 28 &&
            sealedBlob.AsSpan(0, HostFileMagic.Length).SequenceEqual(HostFileMagic))
        {
            if (!allowSoftwareFallbackForTests && !allowLegacySoftwareUnseal)
                throw new CryptographicException("Software-sealed secrets are disabled by policy.");

            byte[] key = ReadExistingFallbackKey(fallbackKeyPath);
            var nonce = sealedBlob.AsSpan(HostFileMagic.Length, 12);
            var tag = sealedBlob.AsSpan(HostFileMagic.Length + 12, 16);
            var cipher = sealedBlob.AsSpan(HostFileMagic.Length + 28);
            byte[] plain = new byte[cipher.Length];
            byte[] aad = Encoding.UTF8.GetBytes("Tether-Linux-Secret-Seal-v2:" + label);
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain, aad);
                return plain;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(plain);
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(aad);
            }
        }

        // Previous S2LN blobs derived from public machine-id values are intentionally rejected.
        // The v1.2.5 fresh-pairing migration removes the old trust and identity files first.
        throw new CryptographicException("Unrecognized or legacy-insecure sealed secret format.");
    }

    private static byte[] LoadOrCreateFallbackKey(string? keyPath)
    {
        string path = keyPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "tether",
            "secret-sealing.key");
        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(directory))
            throw new CryptographicException("Secret sealing key path has no parent directory.");

        lock (KeyFileGate)
        {
            Directory.CreateDirectory(directory);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            if (File.Exists(path))
                return ReadFallbackKey(path);

            byte[] freshKey = RandomNumberGenerator.GetBytes(32);
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None
                };
                if (OperatingSystem.IsLinux())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

                try
                {
                    using var stream = new FileStream(path, options);
                    stream.Write(freshKey);
                    stream.Flush(flushToDisk: true);
                    return (byte[])freshKey.Clone();
                }
                catch (IOException) when (File.Exists(path))
                {
                    return ReadFallbackKey(path);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(freshKey);
            }
        }
    }

    private static byte[] ReadExistingFallbackKey(string? keyPath)
    {
        string path = keyPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "tether",
            "secret-sealing.key");
        if (!File.Exists(path))
            throw new CryptographicException("Host secret sealing key is missing; refusing to create a replacement while unsealing.");
        return ReadFallbackKey(path);
    }

    private static byte[] ReadFallbackKey(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new CryptographicException("Secret sealing key must not be a symbolic link.");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        byte[] key = File.ReadAllBytes(path);
        if (key.Length != 32)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException("Host secret sealing key has an invalid length.");
        }
        return key;
    }

    private static void EnsureSystemdCredsTpm2Version()
    {
        try
        {
            if (!File.Exists(SystemdCredsPath))
                throw new PlatformNotSupportedException("systemd-creds is unavailable.");
            var psi = new ProcessStartInfo(SystemdCredsPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");
            psi.Environment["LC_ALL"] = "C";
            using var process = Process.Start(psi)
                ?? throw new PlatformNotSupportedException("systemd-creds is unavailable.");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync()).Wait(TimeSpan.FromSeconds(3)) || process.ExitCode != 0)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw new PlatformNotSupportedException("Could not determine systemd-creds version.");
            }
            string versionText = stdoutTask.GetAwaiter().GetResult();

            string[] tokens = versionText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int marker = Array.FindIndex(tokens, token => string.Equals(token, "systemd", StringComparison.OrdinalIgnoreCase));
            if (marker < 0 || marker + 1 >= tokens.Length)
                throw new PlatformNotSupportedException("Could not parse systemd-creds version.");

            string majorText = tokens[marker + 1].Split('.')[0];
            if (!int.TryParse(majorText, out int major) || major < 250)
                throw new PlatformNotSupportedException(
                    "Tether requires systemd 250 or later; systemd-creds TPM2 support was introduced in version 250.");
        }
        catch (PlatformNotSupportedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PlatformNotSupportedException(
                "Tether requires systemd 250+ with systemd-creds TPM2 support and a usable TPM 2.0 device.", ex);
        }
    }

    private static bool TrySealWithSystemdTpm2(byte[] plaintext, string label, out byte[]? sealedBytes)
    {
        sealedBytes = null;
        if (!OperatingSystem.IsLinux() ||
            (!File.Exists("/dev/tpmrm0") && !File.Exists("/dev/tpm0"))) return false;
        if (!TryRunSystemdCreds("encrypt", "tpm2", label, plaintext, out sealedBytes) || sealedBytes == null)
        {
            sealedBytes = null;
            return false;
        }
        if (!IsTpm2OnlyCredential(sealedBytes))
        {
            CryptographicOperations.ZeroMemory(sealedBytes);
            sealedBytes = null;
            return false;
        }
        return true;
    }

    private static bool TryUnsealWithSystemdTpm2(byte[] credBytes, string label, out byte[]? plaintext)
    {
        plaintext = null;
        if (!OperatingSystem.IsLinux()) return false;
        return TryRunSystemdCreds("decrypt", null, label, credBytes, out plaintext);
    }

    private static bool IsTpm2OnlyCredential(byte[] credentialBytes)
    {
        if (credentialBytes == null || credentialBytes.Length == 0) return false;
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(Encoding.ASCII.GetString(credentialBytes));
        }
        catch (FormatException)
        {
            return false;
        }

        try
        {
            if (decoded.Length < 16) return false;
            ReadOnlySpan<byte> id = decoded.AsSpan(0, 16);
            foreach (byte[] candidate in Tpm2OnlyCredentialKeyIds)
            {
                if (CryptographicOperations.FixedTimeEquals(id, candidate))
                    return true;
            }
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }

    private static bool TryRunSystemdCreds(
        string command,
        string? keyType,
        string label,
        byte[] input,
        out byte[]? output)
    {
        output = null;
        try
        {
            if (!File.Exists(SystemdCredsPath)) return false;
            var psi = new ProcessStartInfo(SystemdCredsPath)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(command);
            if (!string.IsNullOrEmpty(keyType))
            {
                psi.ArgumentList.Add($"--with-key={keyType}");
                psi.ArgumentList.Add("--tpm2-pcrs=7");
            }
            else
            {
                psi.ArgumentList.Add("--refuse-null");
            }
            psi.ArgumentList.Add($"--name={label}");
            psi.ArgumentList.Add("-");
            psi.ArgumentList.Add("-");
            psi.Environment["LC_ALL"] = "C";

            using var process = Process.Start(psi);
            if (process == null) return false;

            var outputStream = new MemoryStream();
            Task<byte[]> auditDrainTask = process.StandardError.BaseStream.CopyToAsync(Stream.Null)
                .ContinueWith(_ => Array.Empty<byte>(), TaskScheduler.Default);
            Task stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(outputStream);
            Task waitTask = process.WaitForExitAsync();
            Task writeTask = Task.Run(() =>
            {
                try
                {
                    process.StandardInput.BaseStream.Write(input, 0, input.Length);
                    process.StandardInput.Close();
                }
                catch { }
            });

            try
            {
                if (!Task.WhenAll(auditDrainTask, stdoutTask, waitTask, writeTask).Wait(TimeSpan.FromSeconds(30)))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { process.WaitForExit(1000); } catch { }
                    return false;
                }

                if (process.ExitCode != 0 || outputStream.Length == 0)
                    return false;

                output = outputStream.ToArray();
                return true;
            }
            finally
            {
                try
                {
                    byte[] buffer = outputStream.GetBuffer();
                    CryptographicOperations.ZeroMemory(buffer);
                }
                catch { }
                outputStream.Dispose();
            }
        }
        catch
        {
            output = null;
            return false;
        }
    }

    private static void ValidateLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 128)
            throw new ArgumentException("Secret label is invalid.", nameof(label));
        foreach (char c in label)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                throw new ArgumentException("Secret label contains unsupported characters.", nameof(label));
        }
    }
}
