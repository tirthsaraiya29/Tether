using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Tether.Shared.Security;

/// <summary>
/// Hybrid X25519 + ML-KEM-1024 key establishment and AES-256-GCM frame protection.
/// </summary>
public static class HybridKemExchange
{
    public const int X25519KeyBytes = 32;
    public const int MlKem1024PublicKeyBytes = 1568;
    public const int MlKem1024CiphertextBytes = 1568;

    private static readonly byte[] SaltDomain = Encoding.UTF8.GetBytes("Tether-Hybrid-X25519-MLKEM1024-SHA512-v2");
    private static readonly byte[] InfoBytes = Encoding.UTF8.GetBytes("Tether-Hybrid-Session-Keys-SHA512-v3");
    private static readonly byte[] ZeroX25519Secret = new byte[X25519KeyBytes];

    public static (string ServerX25519PubB64, string MlKemCiphertextB64, HybridSessionCipher Cipher) ServerEncapsulate(
        string clientX25519PubB64,
        string clientMlKem1024PubB64,
        byte[] hostSpkiDer,
        byte[] phoneSpkiDer)
    {
        ArgumentNullException.ThrowIfNull(hostSpkiDer);
        ArgumentNullException.ThrowIfNull(phoneSpkiDer);
        if (hostSpkiDer.Length is 0 or > 4096 || phoneSpkiDer.Length is 0 or > 4096)
            throw new CryptographicException("Hybrid KEM identity SPKI is outside protocol limits.");

        byte[] clientX25519Bytes = Convert.FromBase64String(clientX25519PubB64);
        byte[] clientMlKemBytes = Convert.FromBase64String(clientMlKem1024PubB64);
        if (clientX25519Bytes.Length != X25519KeyBytes)
            throw new CryptographicException($"Invalid X25519 public key length: {clientX25519Bytes.Length}");
        if (clientMlKemBytes.Length != MlKem1024PublicKeyBytes)
            throw new CryptographicException($"Invalid ML-KEM-1024 public key length: {clientMlKemBytes.Length}");

        var rng = new SecureRandom();
        var xGen = new X25519KeyPairGenerator();
        xGen.Init(new X25519KeyGenerationParameters(rng));
        var serverXPair = xGen.GenerateKeyPair();
        var serverXPriv = (X25519PrivateKeyParameters)serverXPair.Private;
        var serverXPub = (X25519PublicKeyParameters)serverXPair.Public;

        byte[] x25519Shared = new byte[X25519KeyBytes];
        byte[] mlKemShared = Array.Empty<byte>();
        byte[] ikm = new byte[64];
        byte[] salt = Array.Empty<byte>();
        byte[] okm = new byte[64];
        byte[] c2sKey = new byte[32];
        byte[] s2cKey = new byte[32];
        // BouncyCastle GetEncoded() returns a copy, so ephemeral private key erasure relies on GC.

        try
        {
            var clientXPub = new X25519PublicKeyParameters(clientX25519Bytes, 0);
            var agreement = new X25519Agreement();
            agreement.Init(serverXPriv);
            try
            {
                agreement.CalculateAgreement(clientXPub, x25519Shared, 0);
            }
            catch (InvalidOperationException ex)
            {
                throw new CryptographicException("X25519 agreement rejected an invalid or low-order public key.", ex);
            }
            // RFC 7748 requires rejecting the all-zero shared secret. Accepting it would
            // allow low-order public inputs to collapse the classical contribution.
            if (CryptographicOperations.FixedTimeEquals(x25519Shared, ZeroX25519Secret))
                throw new CryptographicException("X25519 produced an all-zero shared secret.");

            var clientMlKemPub = MLKemPublicKeyParameters.FromEncoding(MLKemParameters.ml_kem_1024, clientMlKemBytes);
            var kemEncap = new MLKemEncapsulator(MLKemParameters.ml_kem_1024);
            kemEncap.Init(new ParametersWithRandom(clientMlKemPub, rng));
            byte[] mlKemCt = new byte[MlKem1024CiphertextBytes];
            mlKemShared = new byte[32];
            kemEncap.Encapsulate(mlKemCt, 0, mlKemCt.Length, mlKemShared, 0, mlKemShared.Length);

            Buffer.BlockCopy(x25519Shared, 0, ikm, 0, 32);
            Buffer.BlockCopy(mlKemShared, 0, ikm, 32, 32);

            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512))
            {
                AppendLengthPrefixed(sha, SaltDomain);
                AppendLengthPrefixed(sha, hostSpkiDer);
                AppendLengthPrefixed(sha, phoneSpkiDer);
                salt = sha.GetHashAndReset();
            }

            HKDF.DeriveKey(HashAlgorithmName.SHA512, ikm, okm, salt, InfoBytes);
            Buffer.BlockCopy(okm, 0, c2sKey, 0, 32);
            Buffer.BlockCopy(okm, 32, s2cKey, 0, 32);

            var cipher = new HybridSessionCipher(sendKey: s2cKey, recvKey: c2sKey);
            return (Convert.ToBase64String(serverXPub.GetEncoded()), Convert.ToBase64String(mlKemCt), cipher);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(x25519Shared);
            CryptographicOperations.ZeroMemory(mlKemShared);
            CryptographicOperations.ZeroMemory(ikm);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(okm);
            CryptographicOperations.ZeroMemory(c2sKey);
            CryptographicOperations.ZeroMemory(s2cKey);
        }
    }

    private static void AppendLengthPrefixed(IncrementalHash hash, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)value.Length));
        hash.AppendData(length);
        hash.AppendData(value);
    }
}

public sealed class HybridSessionCipher : IDisposable
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _sendKey = new byte[32];
    private readonly byte[] _recvKey = new byte[32];
    private readonly object _sendLock = new();
    private readonly object _recvLock = new();
    private ulong _sendSeq;
    private ulong _recvSeq;
    private bool _disposed;

    public HybridSessionCipher(byte[] sendKey, byte[] recvKey)
    {
        if (sendKey.Length != 32 || recvKey.Length != 32)
            throw new ArgumentException("Session keys must be 32 bytes.");
        Buffer.BlockCopy(sendKey, 0, _sendKey, 0, 32);
        Buffer.BlockCopy(recvKey, 0, _recvKey, 0, 32);
    }

    public byte[] EncryptFrame(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        lock (_sendLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Never wrap the sequence counter: the nonce is derived from this value and
            // reusing a nonce with an AES-GCM key would be catastrophic.
            if (_sendSeq == ulong.MaxValue)
                throw new CryptographicException("Hybrid send sequence exhausted; establish a new session.");
            ulong seq = _sendSeq;
            Span<byte> nonce = stackalloc byte[NonceSize];
            nonce.Clear();
            BinaryPrimitives.WriteUInt64BigEndian(nonce.Slice(4), seq);

            Span<byte> aad = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(aad, seq);

            byte[] output = new byte[NonceSize + plaintext.Length + TagSize];
            nonce.CopyTo(output.AsSpan(0, NonceSize));

            using var aes = new AesGcm(_sendKey, TagSize);
            aes.Encrypt(
                nonce,
                plaintext,
                output.AsSpan(NonceSize, plaintext.Length),
                output.AsSpan(NonceSize + plaintext.Length, TagSize),
                aad);
            _sendSeq = seq + 1;
            return output;
        }
    }

    public byte[] DecryptFrame(byte[] encrypted)
    {
        ArgumentNullException.ThrowIfNull(encrypted);
        if (encrypted.Length < NonceSize + TagSize)
            throw new CryptographicException("Encrypted frame is too short.");

        lock (_recvLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_recvSeq == ulong.MaxValue)
                throw new CryptographicException("Hybrid receive sequence exhausted; establish a new session.");
            ulong expectedSeq = _recvSeq;
            var nonce = encrypted.AsSpan(0, NonceSize);
            ulong wireSeq = BinaryPrimitives.ReadUInt64BigEndian(nonce.Slice(4));
            // Strict in-order sequence check assumes reliable ordered TCP delivery.
            if (wireSeq != expectedSeq)
                throw new CryptographicException($"Hybrid frame sequence mismatch (expected {expectedSeq}, got {wireSeq}).");

            Span<byte> aad = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(aad, expectedSeq);

            int cipherLen = encrypted.Length - NonceSize - TagSize;
            byte[] plaintext = new byte[cipherLen];
            try
            {
                using var aes = new AesGcm(_recvKey, TagSize);
                aes.Decrypt(
                    nonce,
                    encrypted.AsSpan(NonceSize, cipherLen),
                    encrypted.AsSpan(NonceSize + cipherLen, TagSize),
                    plaintext,
                    aad);
                // Authentication succeeded. Only now consume the sequence number.
                _recvSeq = expectedSeq + 1;
                return plaintext;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(plaintext);
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_sendLock)
        lock (_recvLock)
        {
            if (_disposed) return;
            _disposed = true;
            CryptographicOperations.ZeroMemory(_sendKey);
            CryptographicOperations.ZeroMemory(_recvKey);
        }
    }
}
