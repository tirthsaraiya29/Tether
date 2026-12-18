using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class HybridKemTests
{
    [Fact]
    public void HybridKem_RoundTrip_EncryptsAndDecryptsFrames()
    {
        var rng = new SecureRandom();
        var xGen = new X25519KeyPairGenerator();
        xGen.Init(new X25519KeyGenerationParameters(rng));
        var clientXPair = xGen.GenerateKeyPair();
        var clientXPriv = (X25519PrivateKeyParameters)clientXPair.Private;
        var clientXPub = (X25519PublicKeyParameters)clientXPair.Public;

        var kGen = new MLKemKeyPairGenerator();
        kGen.Init(new MLKemKeyGenerationParameters(rng, MLKemParameters.ml_kem_1024));
        var clientKPair = kGen.GenerateKeyPair();
        var clientKPriv = (MLKemPrivateKeyParameters)clientKPair.Private;
        var clientKPub = (MLKemPublicKeyParameters)clientKPair.Public;

        byte[] hostSpki = RandomNumberGenerator.GetBytes(91);
        byte[] phoneSpki = RandomNumberGenerator.GetBytes(91);

        var (serverXPubB64, mlKemCtB64, serverCipher) = HybridKemExchange.ServerEncapsulate(
            Convert.ToBase64String(clientXPub.GetEncoded()),
            Convert.ToBase64String(clientKPub.GetEncoded()),
            hostSpki,
            phoneSpki);

        byte[] xShared = new byte[32];
        var agreement = new X25519Agreement();
        agreement.Init(clientXPriv);
        agreement.CalculateAgreement(new X25519PublicKeyParameters(Convert.FromBase64String(serverXPubB64), 0), xShared, 0);

        var decap = new MLKemDecapsulator(MLKemParameters.ml_kem_1024);
        decap.Init(clientKPriv);
        byte[] ct = Convert.FromBase64String(mlKemCtB64);
        byte[] kShared = new byte[32];
        decap.Decapsulate(ct, 0, ct.Length, kShared, 0, kShared.Length);

        byte[] ikm = new byte[64];
        Buffer.BlockCopy(xShared, 0, ikm, 0, 32);
        Buffer.BlockCopy(kShared, 0, ikm, 32, 32);

        using var saltHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        AppendLengthPrefixed(saltHash, "Tether-Hybrid-X25519-MLKEM1024-SHA512-v2"u8.ToArray());
        AppendLengthPrefixed(saltHash, hostSpki);
        AppendLengthPrefixed(saltHash, phoneSpki);
        byte[] salt = saltHash.GetHashAndReset();
        byte[] okm = HKDF.DeriveKey(HashAlgorithmName.SHA512, ikm, 64, salt, "Tether-Hybrid-Session-Keys-SHA512-v3"u8.ToArray());

        using var clientCipher = new HybridSessionCipher(sendKey: okm[..32], recvKey: okm[32..64]);
        using (serverCipher)
        {
            byte[] msg1 = Encoding.UTF8.GetBytes("{\"type\":\"PING\"}");
            byte[] enc1 = clientCipher.EncryptFrame(msg1);
            Assert.Equal(msg1, serverCipher.DecryptFrame(enc1));

            byte[] msg2 = Encoding.UTF8.GetBytes("{\"type\":\"PONG\"}");
            byte[] enc2 = serverCipher.EncryptFrame(msg2);
            Assert.Equal(msg2, clientCipher.DecryptFrame(enc2));
        }

        CryptographicOperations.ZeroMemory(xShared);
        CryptographicOperations.ZeroMemory(kShared);
        CryptographicOperations.ZeroMemory(ikm);
        CryptographicOperations.ZeroMemory(okm);
    }


    [Fact]
    public void HybridKem_RejectsLowOrderAllZeroX25519PublicKey()
    {
        var rng = new SecureRandom();
        var kGen = new MLKemKeyPairGenerator();
        kGen.Init(new MLKemKeyGenerationParameters(rng, MLKemParameters.ml_kem_1024));
        var clientKPair = kGen.GenerateKeyPair();
        var clientKPub = (MLKemPublicKeyParameters)clientKPair.Public;

        Assert.Throws<CryptographicException>(() => HybridKemExchange.ServerEncapsulate(
            Convert.ToBase64String(new byte[32]),
            Convert.ToBase64String(clientKPub.GetEncoded()),
            RandomNumberGenerator.GetBytes(91),
            RandomNumberGenerator.GetBytes(91)));
    }

    private static void AppendLengthPrefixed(IncrementalHash hash, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)value.Length));
        hash.AppendData(length);
        hash.AppendData(value);
    }

    [Fact]
    public void Tpm2LinuxSealer_RoundTrip_PreservesSecret()
    {
        string testDir = Path.Combine(Path.GetTempPath(), "tether_sealer_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);
        string keyPath = Path.Combine(testDir, "secret-sealing.key");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[]? sealedBlob = null;
        byte[]? unsealed = null;
        try
        {
            sealedBlob = Tpm2LinuxSealer.SealSecret(secret, "tether-test", keyPath, allowSoftwareFallbackForTests: true);
            unsealed = Tpm2LinuxSealer.UnsealSecret(sealedBlob, "tether-test", keyPath, allowSoftwareFallbackForTests: true);
            Assert.Equal(secret, unsealed);
            Assert.True(File.Exists(keyPath));
            Assert.Equal(32, new FileInfo(keyPath).Length);
            if (OperatingSystem.IsLinux())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyPath));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (sealedBlob != null) CryptographicOperations.ZeroMemory(sealedBlob);
            if (unsealed != null) CryptographicOperations.ZeroMemory(unsealed);
            try { Directory.Delete(testDir, true); } catch { }
        }
    }

    [Fact]
    public void Tpm2LinuxSealer_RejectsSoftwareSealedSecretsWithoutExplicitTestOptIn()
    {
        string testDir = Path.Combine(Path.GetTempPath(), "tether_sealer_policy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);
        string keyPath = Path.Combine(testDir, "secret-sealing.key");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[]? sealedBlob = null;
        try
        {
            sealedBlob = Tpm2LinuxSealer.SealSecret(
                secret, "tether-policy-test", keyPath, allowSoftwareFallbackForTests: true);
            Assert.Throws<CryptographicException>(() =>
                Tpm2LinuxSealer.UnsealSecret(sealedBlob, "tether-policy-test", keyPath));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (sealedBlob != null) CryptographicOperations.ZeroMemory(sealedBlob);
            try { Directory.Delete(testDir, true); } catch { }
        }
    }

    [Fact]
    public void HybridSessionCipher_InvalidAuthenticationDoesNotConsumeSequence()
    {
        byte[] sendKey = RandomNumberGenerator.GetBytes(32);
        byte[] recvKey = RandomNumberGenerator.GetBytes(32);
        byte[] message = Encoding.UTF8.GetBytes("authenticated frame");

        using var sender = new HybridSessionCipher(sendKey, recvKey);
        using var receiver = new HybridSessionCipher(recvKey, sendKey);

        byte[] validFrame = sender.EncryptFrame(message);
        byte[] tamperedFrame = (byte[])validFrame.Clone();
        tamperedFrame[^1] ^= 0x01;

        Assert.ThrowsAny<CryptographicException>(() => receiver.DecryptFrame(tamperedFrame));
        Assert.Equal(message, receiver.DecryptFrame(validFrame));

        byte[] nextFrame = sender.EncryptFrame(Encoding.UTF8.GetBytes("next"));
        Assert.Equal(Encoding.UTF8.GetBytes("next"), receiver.DecryptFrame(nextFrame));

        CryptographicOperations.ZeroMemory(sendKey);
        CryptographicOperations.ZeroMemory(recvKey);
    }
    [Fact]
    public void Tpm2LinuxSealer_BindsEnvelopeToPurposeAndAuthenticatesCiphertext()
    {
        string testDir = Path.Combine(Path.GetTempPath(), "tether_sealer_integrity_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);
        string keyPath = Path.Combine(testDir, "secret-sealing.key");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[]? sealedBlob = null;
        try
        {
            sealedBlob = Tpm2LinuxSealer.SealSecret(secret, "tether-purpose-a", keyPath, allowSoftwareFallbackForTests: true);
            Assert.ThrowsAny<CryptographicException>(() => Tpm2LinuxSealer.UnsealSecret(sealedBlob!, "tether-purpose-b", keyPath));
            byte[] tampered = (byte[])sealedBlob.Clone();
            tampered[^1] ^= 0x01;
            Assert.ThrowsAny<CryptographicException>(() => Tpm2LinuxSealer.UnsealSecret(tampered, "tether-purpose-a", keyPath));
            CryptographicOperations.ZeroMemory(tampered);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (sealedBlob != null) CryptographicOperations.ZeroMemory(sealedBlob);
            try { Directory.Delete(testDir, true); } catch { }
        }
    }

    [Fact]
    public void HybridSessionCipher_RefusesSequenceCounterWraparound()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var sender = new HybridSessionCipher(key, key);
        using var receiver = new HybridSessionCipher(key, key);
        byte[] frame = sender.EncryptFrame(Encoding.UTF8.GetBytes("frame"));
        typeof(HybridSessionCipher).GetField("_sendSeq", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(sender, ulong.MaxValue);
        Assert.Throws<CryptographicException>(() => sender.EncryptFrame(Array.Empty<byte>()));
        typeof(HybridSessionCipher).GetField("_recvSeq", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(receiver, ulong.MaxValue);
        Assert.Throws<CryptographicException>(() => receiver.DecryptFrame(frame));
        CryptographicOperations.ZeroMemory(key);
        CryptographicOperations.ZeroMemory(frame);
    }

    [Fact]
    public void Tpm2LinuxSealer_RejectsHostAndNullKeyedCredentialHeaders()
    {
        byte[] hostHeader = { 0x5a, 0x1c, 0x6a, 0x86, 0xdf, 0x9d, 0x40, 0x96, 0xb1, 0xd5, 0xa6, 0x5e, 0x08, 0x62, 0xf1, 0x9a };
        byte[] nullHeader = { 0x05, 0x84, 0x69, 0xda, 0xf6, 0xf5, 0x43, 0x24, 0x80, 0x05, 0x49, 0xda, 0x0f, 0x8e, 0xa2, 0xfb };
        foreach (byte[] header in new[] { hostHeader, nullHeader })
        {
            byte[] credential = new byte[64];
            Buffer.BlockCopy(header, 0, credential, 0, header.Length);
            byte[] base64 = Encoding.ASCII.GetBytes(Convert.ToBase64String(credential));
            byte[] blob = new byte[4 + base64.Length];
            Buffer.BlockCopy("T2LN"u8.ToArray(), 0, blob, 0, 4);
            Buffer.BlockCopy(base64, 0, blob, 4, base64.Length);
            try
            {
                Assert.Throws<CryptographicException>(() =>
                    Tpm2LinuxSealer.UnsealSecret(blob, "tether-host-key-rejection"));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(blob);
                CryptographicOperations.ZeroMemory(base64);
                CryptographicOperations.ZeroMemory(credential);
            }
        }
    }

    [Fact]
    public void Tpm2LinuxSealer_DoesNotCreateReplacementKeyWhenUnsealing()
    {
        string testDir = Path.Combine(Path.GetTempPath(), "tether_sealer_missing_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);
        string keyPath = Path.Combine(testDir, "secret-sealing.key");
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[]? sealedBlob = null;
        try
        {
            sealedBlob = Tpm2LinuxSealer.SealSecret(secret, "tether-missing-key", keyPath, allowSoftwareFallbackForTests: true);
            File.Delete(keyPath);
            Assert.Throws<CryptographicException>(() =>
                Tpm2LinuxSealer.UnsealSecret(sealedBlob!, "tether-missing-key", keyPath, allowSoftwareFallbackForTests: true));
            Assert.False(File.Exists(keyPath));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            if (sealedBlob != null) CryptographicOperations.ZeroMemory(sealedBlob);
            try { Directory.Delete(testDir, true); } catch { }
        }
    }

}
