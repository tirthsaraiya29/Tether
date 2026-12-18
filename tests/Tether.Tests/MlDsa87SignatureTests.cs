using System;
using System.Security.Cryptography;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public sealed class MlDsa87SignatureTests
{
    [Fact]
    public void GenerateSignVerify_UsesFips204MlDsa87Sizes()
    {
        byte[] seed = MlDsa87Signature.GenerateSeed();
        byte[] message = "TETHER-PQC-TEST-v1"u8.ToArray();
        byte[] publicKey = Array.Empty<byte>();
        byte[] signature = Array.Empty<byte>();
        try
        {
            Assert.Equal(MlDsa87Signature.SeedSizeBytes, seed.Length);
            publicKey = MlDsa87Signature.GetPublicKey(seed);
            signature = MlDsa87Signature.Sign(seed, message);

            Assert.Equal(MlDsa87Signature.PublicKeySizeBytes, publicKey.Length);
            Assert.Equal(MlDsa87Signature.SignatureSizeBytes, signature.Length);
            Assert.True(MlDsa87Signature.Verify(publicKey, message, signature));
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
        byte[] seed = MlDsa87Signature.GenerateSeed();
        byte[] otherSeed = MlDsa87Signature.GenerateSeed();
        byte[] message = "TETHER-TRANSCRIPT-v1"u8.ToArray();
        byte[] publicKey = MlDsa87Signature.GetPublicKey(seed);
        byte[] otherPublicKey = MlDsa87Signature.GetPublicKey(otherSeed);
        byte[] signature = MlDsa87Signature.Sign(seed, message);
        try
        {
            byte[] modifiedMessage = (byte[])message.Clone();
            modifiedMessage[0] ^= 0x01;
            byte[] modifiedSignature = (byte[])signature.Clone();
            modifiedSignature[^1] ^= 0x01;

            Assert.False(MlDsa87Signature.Verify(publicKey, modifiedMessage, signature));
            Assert.False(MlDsa87Signature.Verify(publicKey, message, modifiedSignature));
            Assert.False(MlDsa87Signature.Verify(otherPublicKey, message, signature));
            Assert.False(MlDsa87Signature.Verify(publicKey[..^1], message, signature));
            Assert.False(MlDsa87Signature.Verify(publicKey, message, signature[..^1]));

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
        Assert.Throws<ArgumentException>(() => MlDsa87Signature.Sign(new byte[31], Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => MlDsa87Signature.GetPublicKey(new byte[33]));
    }
}
