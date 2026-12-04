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
        byte[] hostPqc = new byte[MlDsa65Signature.PublicKeySizeBytes];
        byte[] phonePqc = new byte[MlDsa65Signature.PublicKeySizeBytes];
        byte[] hostX = new byte[32];
        byte[] kemCiphertext = new byte[1088];
        Array.Fill(hostPqc, (byte)0x11);
        Array.Fill(phonePqc, (byte)0x22);
        Array.Fill(hostX, (byte)0x33);
        Array.Fill(kemCiphertext, (byte)0x44);
        byte[] hostEc = "host-ec-spki"u8.ToArray();
        byte[] phoneEc = "phone-ec-spki"u8.ToArray();

        byte[] transcript = PqcHandshakeTranscript.Build(
            "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
            hostEc, phoneEc, hostX, kemCiphertext, "0123456789abcdef");
        try
        {
            string hash = Convert.ToHexString(SHA512.HashData(transcript)).ToLowerInvariant();
            Assert.Equal("32db6ea512c26e532b485bc1dae9cec337a1df835b47aff953a92bee97b64b127006ffddd10fc7dfc4063cd6cd7a8ca86cef69c0ff2525c8e17d3b0c1a71446f", hash);
        }
        finally
        {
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
        byte[] key = new byte[MlDsa65Signature.PublicKeySizeBytes];
        Array.Fill(key, (byte)1);
        Assert.Throws<CryptographicException>(() => PqcHandshakeTranscript.Build(
            "pairing", new byte[31], nonce, key, key, new byte[] { 1 }, new byte[] { 2 },
            new byte[32], new byte[1088], ""));
        Assert.Throws<ArgumentException>(() => PqcHandshakeTranscript.Build(
            "unknown", nonce, nonce, key, key, new byte[] { 1 }, new byte[] { 2 },
            new byte[32], new byte[1088], ""));
    }
}
