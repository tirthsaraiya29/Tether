using System;
using System.Security.Cryptography;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class MlDsa65ManifestSignatureTests
{
    [Fact]
    public void ManifestSignature_RoundTripsAndRejectsTampering()
    {
        byte[] seed = MlDsa65ManifestSignature.GenerateSeed();
        byte[] otherSeed = MlDsa65ManifestSignature.GenerateSeed();
        byte[] message = "TETHER-UPDATE-MANIFEST-ML-DSA-65-TEST-v1"u8.ToArray();
        byte[] publicKey = MlDsa65ManifestSignature.GetPublicKey(seed);
        byte[] otherPublicKey = MlDsa65ManifestSignature.GetPublicKey(otherSeed);
        byte[] signature = MlDsa65ManifestSignature.Sign(seed, message);
        byte[] tampered = (byte[])message.Clone();
        tampered[^1] ^= 0x01;
        try
        {
            Assert.Equal(1952, publicKey.Length);
            Assert.Equal(3309, signature.Length);
            Assert.True(MlDsa65ManifestSignature.IsValidPublicKey(publicKey));
            Assert.True(MlDsa65ManifestSignature.Verify(publicKey, message, signature));
            Assert.False(MlDsa65ManifestSignature.Verify(publicKey, tampered, signature));
            Assert.False(MlDsa65ManifestSignature.Verify(otherPublicKey, message, signature));
            Assert.False(MlDsa65ManifestSignature.Verify(publicKey, message, signature.AsSpan(1).ToArray()));
            Assert.False(MlDsa65ManifestSignature.IsValidPublicKey(new byte[1951]));
            string pinnedKey = Convert.ToBase64String(publicKey);
            Assert.True(AuthenticodeVerifier.VerifyManifestMlDsa65Signature(message, signature, pinnedKey));
            Assert.False(AuthenticodeVerifier.VerifyManifestMlDsa65Signature(tampered, signature, pinnedKey));
            Assert.False(AuthenticodeVerifier.VerifyManifestMlDsa65Signature(message, signature, ""));
            Assert.False(AuthenticodeVerifier.VerifyManifestMlDsa65Signature(message, signature.AsSpan(1).ToArray(), pinnedKey));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(otherSeed);
            CryptographicOperations.ZeroMemory(message);
            CryptographicOperations.ZeroMemory(publicKey);
            CryptographicOperations.ZeroMemory(otherPublicKey);
            CryptographicOperations.ZeroMemory(signature);
            CryptographicOperations.ZeroMemory(tampered);
        }
    }
}
