using System;
using System.Security.Cryptography;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class MlDsa65SignatureTests
{
    [Fact]
    public void GenerateSignVerify_UsesFips204MlDsa65Sizes()
    {
        byte[] seed = MlDsa65Signature.GenerateSeed();
        byte[] message = "TETHER-PQC-TEST-v1"u8.ToArray();
        byte[] publicKey = Array.Empty<byte>();
        byte[] signature = Array.Empty<byte>();
        try
        {
            Assert.Equal(MlDsa65Signature.SeedSizeBytes, seed.Length);
            publicKey = MlDsa65Signature.GetPublicKey(seed);
            signature = MlDsa65Signature.Sign(seed, message);

            Assert.Equal(MlDsa65Signature.PublicKeySizeBytes, publicKey.Length);
            Assert.Equal(MlDsa65Signature.SignatureSizeBytes, signature.Length);
            Assert.True(MlDsa65Signature.Verify(publicKey, message, signature));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(message);
            CryptographicOperations.ZeroMemory(publicKey);
            CryptographicOperations.ZeroMemory(signature);
        }
    }

    [Fact]
    public void Verify_RejectsModifiedMessageSignatureAndWrongPublicKey()
    {
        byte[] seed = MlDsa65Signature.GenerateSeed();
        byte[] otherSeed = MlDsa65Signature.GenerateSeed();
        byte[] message = "TETHER-TRANSCRIPT-v1"u8.ToArray();
        byte[] publicKey = MlDsa65Signature.GetPublicKey(seed);
        byte[] otherPublicKey = MlDsa65Signature.GetPublicKey(otherSeed);
        byte[] signature = MlDsa65Signature.Sign(seed, message);
        try
        {
            byte[] modifiedMessage = (byte[])message.Clone();
            modifiedMessage[0] ^= 0x01;
            byte[] modifiedSignature = (byte[])signature.Clone();
            modifiedSignature[^1] ^= 0x01;

            Assert.False(MlDsa65Signature.Verify(publicKey, modifiedMessage, signature));
            Assert.False(MlDsa65Signature.Verify(publicKey, message, modifiedSignature));
            Assert.False(MlDsa65Signature.Verify(otherPublicKey, message, signature));
            Assert.False(MlDsa65Signature.Verify(publicKey[..^1], message, signature));
            Assert.False(MlDsa65Signature.Verify(publicKey, message, signature[..^1]));

            CryptographicOperations.ZeroMemory(modifiedMessage);
            CryptographicOperations.ZeroMemory(modifiedSignature);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(otherSeed);
            CryptographicOperations.ZeroMemory(message);
            CryptographicOperations.ZeroMemory(publicKey);
            CryptographicOperations.ZeroMemory(otherPublicKey);
            CryptographicOperations.ZeroMemory(signature);
        }
    }

    [Fact]
    public void Sign_RejectsIncorrectSeedLength()
    {
        Assert.Throws<ArgumentException>(() => MlDsa65Signature.Sign(new byte[31], Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => MlDsa65Signature.GetPublicKey(new byte[33]));
    }
}
