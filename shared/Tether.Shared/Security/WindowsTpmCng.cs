using System;
using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Tether.Shared.Security;

/// <summary> AES-256-GCM secrets wrapped by a non-exportable RSA-2048 TPM 2.0 CNG machine key. </summary>
[SupportedOSPlatform("windows")]
public static class WindowsTpmCng
{
    private const string TrustWrappingKeyName = "TetherTrustWrappingKey_TPM";
    private const string CredentialWrappingKeyName = "TetherCredentialVaultWrappingKey_TPM";
    private const string PqcIdentityWrappingKeyName = "TetherPqcIdentityWrappingKey_TPM";
    private const string FallbackAuthWrappingKeyName = "TetherFallbackAuthWrappingKey_TPM";
    private const string PanicIntegrityWrappingKeyName = "TetherPanicIntegrityWrappingKey_TPM";
    private const string LocalUiTokenWrappingKeyName = "TetherLocalUiTokenWrappingKey_TPM";
    private static readonly byte[] Magic = "T2WN"u8.ToArray();
    private static readonly object KeyGate = new();

    public static byte[] WrapSecret(byte[] plaintext, bool machineKey = true) => WrapSecretWithKey(plaintext, machineKey, TrustWrappingKeyName);
    public static byte[] UnwrapSecret(byte[] blob, bool machineKey = true) => UnwrapSecretWithKey(blob, machineKey, TrustWrappingKeyName);
    public static byte[] WrapCredential(byte[] plaintext) => WrapSecretWithKey(plaintext, true, CredentialWrappingKeyName);
    public static byte[] UnwrapCredential(byte[] blob) => UnwrapSecretWithKey(blob, true, CredentialWrappingKeyName);
    public static byte[] WrapPqcIdentitySeed(byte[] seed) => WrapSecretWithKey(seed, true, PqcIdentityWrappingKeyName);
    public static byte[] UnwrapPqcIdentitySeed(byte[] blob) => UnwrapSecretWithKey(blob, true, PqcIdentityWrappingKeyName);
    public static byte[] WrapFallbackAuth(byte[] payload) => WrapSecretWithKey(payload, true, FallbackAuthWrappingKeyName);
    public static byte[] UnwrapFallbackAuth(byte[] blob) => UnwrapSecretWithKey(blob, true, FallbackAuthWrappingKeyName);
    public static byte[] WrapPanicIntegrityKey(byte[] key) => WrapSecretWithKey(key, true, PanicIntegrityWrappingKeyName);
    public static byte[] UnwrapPanicIntegrityKey(byte[] blob) => UnwrapSecretWithKey(blob, true, PanicIntegrityWrappingKeyName);
    public static bool IsTpmWrapped(byte[]? blob) => blob is { Length: > 32 } && blob.AsSpan(0, Magic.Length).SequenceEqual(Magic);

    private static byte[] WrapSecretWithKey(byte[] plaintext, bool machineKey, string keyName)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        if (plaintext.Length == 0) throw new ArgumentException("Secret cannot be empty.", nameof(plaintext));
        byte[] dek = RandomNumberGenerator.GetBytes(32), nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16], cipher = new byte[plaintext.Length], wrappedDek = Array.Empty<byte>();
        try
        {
            using (var aes = new AesGcm(dek, 16)) aes.Encrypt(nonce, plaintext, cipher, tag);
            using var tpmRsa = OpenOrCreateTpmWrappingKey(machineKey, keyName);
            wrappedDek = tpmRsa.Encrypt(dek, RSAEncryptionPadding.OaepSHA256);
            byte[] output = new byte[Magic.Length + 4 + wrappedDek.Length + 12 + 16 + cipher.Length];
            Buffer.BlockCopy(Magic, 0, output, 0, Magic.Length);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(Magic.Length, 4), wrappedDek.Length);
            int offset = Magic.Length + 4;
            Buffer.BlockCopy(wrappedDek, 0, output, offset, wrappedDek.Length); offset += wrappedDek.Length;
            Buffer.BlockCopy(nonce, 0, output, offset, 12); offset += 12;
            Buffer.BlockCopy(tag, 0, output, offset, 16); offset += 16;
            Buffer.BlockCopy(cipher, 0, output, offset, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(cipher);
            CryptographicOperations.ZeroMemory(wrappedDek);
        }
    }

    private static byte[] UnwrapSecretWithKey(byte[] blob, bool machineKey, string keyName)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (!IsTpmWrapped(blob)) throw new CryptographicException("Blob is not TPM-CNG wrapped.");
        int wrappedLen = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(Magic.Length, 4));
        int offset = Magic.Length + 4;
        if (wrappedLen != 256 || blob.Length <= offset + wrappedLen + 28) throw new CryptographicException("Corrupted TPM-CNG wrapped secret header.");
        byte[] wrappedDek = blob.AsSpan(offset, wrappedLen).ToArray(); offset += wrappedLen;
        var nonce = blob.AsSpan(offset, 12); offset += 12;
        var tag = blob.AsSpan(offset, 16); offset += 16;
        var cipher = blob.AsSpan(offset);
        byte[] dek = Array.Empty<byte>(), plain = new byte[cipher.Length];
        try
        {
            using var tpmRsa = OpenExistingTpmWrappingKey(machineKey, keyName);
            dek = tpmRsa.Decrypt(wrappedDek, RSAEncryptionPadding.OaepSHA256);
            if (dek.Length != 32) throw new CryptographicException("Invalid TPM-wrapped data key.");
            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        catch { CryptographicOperations.ZeroMemory(plain); throw; }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(wrappedDek);
        }
    }

    private static RSACng OpenOrCreateTpmWrappingKey(bool machineKey, string keyName)
    {
        lock (KeyGate)
        {
            var options = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
            if (CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options))
                return new RSACng(CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options));
            var creation = new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftPlatformCryptoProvider,
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Decryption,
                KeyCreationOptions = machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None
            };
            creation.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
            return new RSACng(CngKey.Create(CngAlgorithm.Rsa, keyName, creation));
        }
    }

    private static RSACng OpenExistingTpmWrappingKey(bool machineKey, string keyName)
    {
        lock (KeyGate)
        {
            var options = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
            if (!CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options))
                throw new CryptographicException("The required TPM 2.0 wrapping key is not provisioned.");
            return new RSACng(CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider, options));
        }
    }
}
