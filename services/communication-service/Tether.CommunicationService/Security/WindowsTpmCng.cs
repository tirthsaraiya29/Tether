using System;
using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Tether.CommunicationService.Security;

/// <summary>
/// Wraps and unwraps secrets using a non-exportable RSA-2048 key locked inside the
/// Windows TPM 2.0 via Windows Cryptography API: Next Generation (CNG).
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsTpmCng
{
    private const string WrappingKeyName = "TetherTrustWrappingKey_TPM";
    private static readonly byte[] Magic = "T2WN"u8.ToArray();
    private static readonly object KeyGate = new();

    public static byte[] WrapSecret(byte[] plaintext, bool machineKey = true)
    {
        byte[] dek = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plaintext.Length];
        byte[] wrappedDek = Array.Empty<byte>();

        try
        {
            using (var aes = new AesGcm(dek, 16))
            {
                aes.Encrypt(nonce, plaintext, cipher, tag);
            }

            using var tpmRsa = OpenOrCreateTpmWrappingKey(machineKey);
            wrappedDek = tpmRsa.Encrypt(dek, RSAEncryptionPadding.OaepSHA256);

            byte[] output = new byte[Magic.Length + 4 + wrappedDek.Length + 12 + 16 + cipher.Length];
            Buffer.BlockCopy(Magic, 0, output, 0, Magic.Length);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(Magic.Length, 4), wrappedDek.Length);
            int offset = Magic.Length + 4;
            Buffer.BlockCopy(wrappedDek, 0, output, offset, wrappedDek.Length);
            offset += wrappedDek.Length;
            Buffer.BlockCopy(nonce, 0, output, offset, 12);
            offset += 12;
            Buffer.BlockCopy(tag, 0, output, offset, 16);
            offset += 16;
            Buffer.BlockCopy(cipher, 0, output, offset, cipher.Length);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static byte[] UnwrapSecret(byte[] blob, bool machineKey = true)
    {
        if (!IsTpmWrapped(blob))
            throw new CryptographicException("Blob is not TPM-CNG wrapped.");

        int wrappedLen = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(Magic.Length, 4));
        int offset = Magic.Length + 4;
        if (wrappedLen <= 0 || blob.Length < offset + wrappedLen + 28)
            throw new CryptographicException("Corrupted TPM-CNG wrapped secret header.");

        byte[] wrappedDek = blob.AsSpan(offset, wrappedLen).ToArray();
        offset += wrappedLen;
        var nonce = blob.AsSpan(offset, 12);
        offset += 12;
        var tag = blob.AsSpan(offset, 16);
        offset += 16;
        var cipher = blob.AsSpan(offset);

        byte[] dek = Array.Empty<byte>();
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var tpmRsa = OpenOrCreateTpmWrappingKey(machineKey);
            dek = tpmRsa.Decrypt(wrappedDek, RSAEncryptionPadding.OaepSHA256);

            using var aes = new AesGcm(dek, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static bool IsTpmWrapped(byte[] blob) =>
        blob.Length > Magic.Length + 4 + 28 && blob.AsSpan(0, Magic.Length).SequenceEqual(Magic);

    private static RSACng OpenOrCreateTpmWrappingKey(bool machineKey)
    {
        lock (KeyGate)
        {
            var openOpts = machineKey ? CngKeyOpenOptions.MachineKey : CngKeyOpenOptions.None;
            if (CngKey.Exists(WrappingKeyName, CngProvider.MicrosoftPlatformCryptoProvider, openOpts))
            {
                var existing = CngKey.Open(WrappingKeyName, CngProvider.MicrosoftPlatformCryptoProvider, openOpts);
                return new RSACng(existing);
            }

            var creationParams = new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftPlatformCryptoProvider,
                ExportPolicy = CngExportPolicies.None,
                KeyUsage = CngKeyUsages.Decryption,
                KeyCreationOptions = machineKey ? CngKeyCreationOptions.MachineKey : CngKeyCreationOptions.None
            };
            creationParams.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
            var created = CngKey.Create(CngAlgorithm.Rsa, WrappingKeyName, creationParams);
            return new RSACng(created);
        }
    }
}
