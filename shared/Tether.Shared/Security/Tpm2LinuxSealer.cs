using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Tether.Shared.Security;

/// <summary>
/// Wraps secrets on Linux using TPM 2.0 via systemd-creds when /dev/tpmrm0 is accessible,
/// falling back to a machine-bound AES-256-GCM envelope with strict memory zeroing.
/// </summary>
public static class Tpm2LinuxSealer
{
    private static readonly byte[] TpmMagic = "T2LN"u8.ToArray();
    private static readonly byte[] SwMagic = "S2LN"u8.ToArray();
    private static readonly byte[] FallbackPurpose = Encoding.UTF8.GetBytes("Tether-Linux-Secret-Seal-v1");

    public static byte[] SealSecret(byte[] plaintext, string label)
    {
        if (TrySealWithSystemdTpm2(plaintext, label, out byte[]? tpmBlob) && tpmBlob != null)
        {
            byte[] result = new byte[TpmMagic.Length + tpmBlob.Length];
            Buffer.BlockCopy(TpmMagic, 0, result, 0, TpmMagic.Length);
            Buffer.BlockCopy(tpmBlob, 0, result, TpmMagic.Length, tpmBlob.Length);
            return result;
        }

        byte[] key = DeriveMachineKey(label);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plaintext.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag);

            byte[] result = new byte[SwMagic.Length + 12 + 16 + cipher.Length];
            Buffer.BlockCopy(SwMagic, 0, result, 0, SwMagic.Length);
            Buffer.BlockCopy(nonce, 0, result, SwMagic.Length, 12);
            Buffer.BlockCopy(tag, 0, result, SwMagic.Length + 12, 16);
            Buffer.BlockCopy(cipher, 0, result, SwMagic.Length + 28, cipher.Length);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] UnsealSecret(byte[] sealedBlob, string label)
    {
        if (sealedBlob.Length > TpmMagic.Length && sealedBlob.AsSpan(0, TpmMagic.Length).SequenceEqual(TpmMagic))
        {
            byte[] credBytes = sealedBlob.AsSpan(TpmMagic.Length).ToArray();
            if (TryUnsealWithSystemdTpm2(credBytes, label, out byte[]? plain) && plain != null)
                return plain;
            throw new CryptographicException("Failed to unseal TPM2-protected secret.");
        }

        if (sealedBlob.Length > SwMagic.Length + 28 && sealedBlob.AsSpan(0, SwMagic.Length).SequenceEqual(SwMagic))
        {
            byte[] key = DeriveMachineKey(label);
            var nonce = sealedBlob.AsSpan(SwMagic.Length, 12);
            var tag = sealedBlob.AsSpan(SwMagic.Length + 12, 16);
            var cipher = sealedBlob.AsSpan(SwMagic.Length + 28);
            byte[] plain = new byte[cipher.Length];
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return plain;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        throw new CryptographicException("Unrecognized sealed secret format.");
    }

    private static bool TrySealWithSystemdTpm2(byte[] plaintext, string label, out byte[]? sealedBytes)
    {
        sealedBytes = null;
        if (!OperatingSystem.IsLinux() || !File.Exists("/dev/tpmrm0")) return false;
        try
        {
            var psi = new ProcessStartInfo("systemd-creds", $"encrypt --with-key=tpm2 --name={label} - -")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.StandardInput.BaseStream.Write(plaintext, 0, plaintext.Length);
            proc.StandardInput.Close();
            using var ms = new MemoryStream();
            proc.StandardOutput.BaseStream.CopyTo(ms);
            proc.WaitForExit(3000);
            if (proc.ExitCode != 0 || ms.Length == 0) return false;
            sealedBytes = ms.ToArray();
            return true;
        }
        catch { return false; }
    }

    private static bool TryUnsealWithSystemdTpm2(byte[] credBytes, string label, out byte[]? plaintext)
    {
        plaintext = null;
        if (!OperatingSystem.IsLinux()) return false;
        try
        {
            var psi = new ProcessStartInfo("systemd-creds", $"decrypt --name={label} - -")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.StandardInput.BaseStream.Write(credBytes, 0, credBytes.Length);
            proc.StandardInput.Close();
            using var ms = new MemoryStream();
            proc.StandardOutput.BaseStream.CopyTo(ms);
            proc.WaitForExit(3000);
            if (proc.ExitCode != 0) return false;
            plaintext = ms.ToArray();
            return true;
        }
        catch { return false; }
    }

    private static byte[] DeriveMachineKey(string label)
    {
        string machineId = File.Exists("/etc/machine-id")
            ? File.ReadAllText("/etc/machine-id").Trim()
            : (File.Exists("/var/lib/dbus/machine-id") ? File.ReadAllText("/var/lib/dbus/machine-id").Trim() : Environment.MachineName);
        byte[] ikm = Encoding.UTF8.GetBytes(machineId);
        byte[] salt = Encoding.UTF8.GetBytes(label);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, FallbackPurpose);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }
}
