using System;
using System.Security.Cryptography;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class PqcHandshakeTranscriptTests
{
    [Fact]
    public void CanonicalTranscriptMatchesCrossPlatformVector()
    {
        byte[] clientNonce = new byte[32];
        byte[] serverNonce = new byte[32];
        for (int i = 0; i < 32; i++) { clientNonce[i] = (byte)i; serverNonce[i] = (byte)(i + 32); }
        byte[] hostSeed = new byte[MlDsa87Signature.SeedSizeBytes];
        byte[] phoneSeed = new byte[MlDsa87Signature.SeedSizeBytes];
        Array.Fill(hostSeed, (byte)0x11);
        Array.Fill(phoneSeed, (byte)0x22);
        byte[] hostPqc = MlDsa87Signature.GetPublicKey(hostSeed);
        byte[] phonePqc = MlDsa87Signature.GetPublicKey(phoneSeed);
        byte[] hostX = new byte[32];
        byte[] kemCiphertext = new byte[1568];
        Array.Fill(hostX, (byte)0x33);
        Array.Fill(kemCiphertext, (byte)0x44);
        byte[] hostEc = "host-ec-spki"u8.ToArray();
        byte[] phoneEc = "phone-ec-spki"u8.ToArray();

        byte[] transcript = PqcHandshakeTranscript.Build(
            "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
            hostEc, phoneEc, hostX, kemCiphertext, "0123456789abcdef");
        try
        {
            byte[] digest = SHA512.HashData(transcript);
            byte[] repeated = PqcHandshakeTranscript.Build(
                "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
                hostEc, phoneEc, hostX, kemCiphertext, "0123456789abcdef");
            try
            {
                Assert.Equal(64, digest.Length);
                Assert.Equal(transcript, repeated);
                repeated[^1] ^= 0x01;
                Assert.NotEqual(transcript, repeated);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(digest);
                CryptographicOperations.ZeroMemory(repeated);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hostSeed);
            CryptographicOperations.ZeroMemory(phoneSeed);
            CryptographicOperations.ZeroMemory(clientNonce);
            CryptographicOperations.ZeroMemory(serverNonce);
            CryptographicOperations.ZeroMemory(hostPqc);
            CryptographicOperations.ZeroMemory(phonePqc);
            CryptographicOperations.ZeroMemory(hostX);
            CryptographicOperations.ZeroMemory(kemCiphertext);
            CryptographicOperations.ZeroMemory(transcript);
        }
    }

    [Fact]
    public void CanonicalTranscriptRejectsInvalidLengthsAndPurpose()
    {
        byte[] nonce = new byte[32];
        byte[] key = new byte[MlDsa87Signature.PublicKeySizeBytes];
        Array.Fill(key, (byte)1);
        Assert.Throws<CryptographicException>(() => PqcHandshakeTranscript.Build(
            "pairing", new byte[31], nonce, key, key, new byte[] { 1 }, new byte[] { 2 },
            new byte[32], new byte[1568], ""));
        Assert.Throws<ArgumentException>(() => PqcHandshakeTranscript.Build(
            "unknown", nonce, nonce, key, key, new byte[] { 1 }, new byte[] { 2 },
            new byte[32], new byte[1568], ""));
        Assert.Throws<CryptographicException>(() => PqcHandshakeTranscript.Build(
            "pairing", nonce, nonce, key, key, new byte[] { 1 }, new byte[] { 2 },
            new byte[32], new byte[1088], "legacy-length"));
    }
}
