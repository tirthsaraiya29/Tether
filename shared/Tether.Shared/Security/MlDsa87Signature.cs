using System;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
namespace Tether.Shared.Security;
public static class MlDsa87Signature
{
    public const string Algorithm = "ML-DSA-87";
    public const int SeedSizeBytes = 32;
    public const int PublicKeySizeBytes = 2592;
    public const int SignatureSizeBytes = 4627;
    private static readonly MLDsaParameters Parameters = MLDsaParameters.ml_dsa_87;
    public static byte[] GenerateSeed()
    {
        byte[] seed = new byte[SeedSizeBytes];
        RandomNumberGenerator.Fill(seed);
        return seed;
    }
    public static byte[] GetPublicKey(byte[] privateSeed)
    {
        ValidateSeed(privateSeed);
        var privateKey = MLDsaPrivateKeyParameters.FromSeed(Parameters, privateSeed);
        byte[] publicKey = privateKey.GetPublicKeyEncoded();
        if (publicKey.Length != PublicKeySizeBytes)
        {
            CryptographicOperations.ZeroMemory(publicKey);
            throw new CryptographicException("Bouncy Castle returned an unexpected ML-DSA-87 public-key length.");
        }
        return publicKey;
    }
    public static byte[] Sign(byte[] privateSeed, byte[] message)
    {
        ValidateSeed(privateSeed);
        ArgumentNullException.ThrowIfNull(message);
        var privateKey = MLDsaPrivateKeyParameters.FromSeed(Parameters, privateSeed);
        var signer = new MLDsaSigner(Parameters, deterministic: false);
        signer.Init(forSigning: true, new ParametersWithRandom(privateKey, new SecureRandom()));
        signer.BlockUpdate(message, 0, message.Length);
        byte[] signature = signer.GenerateSignature();
        if (signature.Length != SignatureSizeBytes)
        {
            CryptographicOperations.ZeroMemory(signature);
            throw new CryptographicException("Bouncy Castle returned an unexpected ML-DSA-87 signature length.");
        }
        return signature;
    }
    public static bool IsValidPublicKey(byte[]? publicKey)
    {
        if (publicKey == null || publicKey.Length != PublicKeySizeBytes) return false;
        try
        {
            _ = MLDsaPublicKeyParameters.FromEncoding(Parameters, publicKey);
            return true;
        }
        catch { return false; }
    }
    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(publicKey);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signature);
        if (publicKey.Length != PublicKeySizeBytes || signature.Length != SignatureSizeBytes)
            return false;
        try
        {
            var key = MLDsaPublicKeyParameters.FromEncoding(Parameters, publicKey);
            var verifier = new MLDsaSigner(Parameters, deterministic: false);
            verifier.Init(forSigning: false, key);
            verifier.BlockUpdate(message, 0, message.Length);
            return verifier.VerifySignature(signature);
        }
        catch
        {
            return false;
        }
    }
    private static void ValidateSeed(byte[]? seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (seed.Length != SeedSizeBytes)
            throw new ArgumentException("ML-DSA-87 private seed must be exactly 32 bytes.", nameof(seed));
    }
}
