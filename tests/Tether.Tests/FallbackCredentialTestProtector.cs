using System;
using System.Security.Cryptography;
using System.Text;

namespace Tether.Tests;

/// <summary>Test-only authenticated envelope. Never used by production code.</summary>
internal static class FallbackCredentialTestProtector
{
    private static readonly byte[] Key = SHA256.HashData(Encoding.UTF8.GetBytes("Tether test-only fallback envelope key v1"));

    public static byte[] Wrap(byte[] plaintext)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] cipher = new byte[plaintext.Length];
        byte[] envelope = new byte[4 + nonce.Length + tag.Length + cipher.Length];
        try
        {
            using var aes = new AesGcm(Key, 16);
            aes.Encrypt(nonce, plaintext, cipher, tag, "TETHER-TEST-FALLBACK-v1"u8);
            "TST1"u8.CopyTo(envelope);
            nonce.CopyTo(envelope, 4);
            tag.CopyTo(envelope, 16);
            cipher.CopyTo(envelope, 32);
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(cipher);
        }
    }

    public static byte[] Unwrap(byte[] envelope)
    {
        if (envelope == null || envelope.Length < 32 ||
            !envelope.AsSpan(0, 4).SequenceEqual("TST1"u8))
            throw new CryptographicException("Invalid test envelope.");
        byte[] plaintext = new byte[envelope.Length - 32];
        try
        {
            using var aes = new AesGcm(Key, 16);
            aes.Decrypt(envelope.AsSpan(4, 12), envelope.AsSpan(32), envelope.AsSpan(16, 16),
                plaintext, "TETHER-TEST-FALLBACK-v1"u8);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }
}
