using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Security.Cryptography;

namespace Tether.Shared.Security;

/// <summary>
/// Canonical, length-prefixed application authentication transcript. Both peers sign the
/// exact same bytes; transport JSON serialization and property ordering are not trusted.
/// </summary>
public static class PqcHandshakeTranscript
{
    private static readonly byte[] Domain = "TETHER-PQC-HANDSHAKE-CNSA2-MLKEM1024-MLDSA87-v4"u8.ToArray();

    public static byte[] Build(
        string purpose,
        byte[] clientNonce,
        byte[] serverNonce,
        byte[] hostPqcPublicKey,
        byte[] phonePqcPublicKey,
        byte[] hostEcSpki,
        byte[] phoneEcSpki,
        byte[] serverX25519PublicKey,
        byte[] mlKem1024Ciphertext,
        string requestId)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        ArgumentNullException.ThrowIfNull(clientNonce);
        ArgumentNullException.ThrowIfNull(serverNonce);
        ArgumentNullException.ThrowIfNull(hostPqcPublicKey);
        ArgumentNullException.ThrowIfNull(phonePqcPublicKey);
        ArgumentNullException.ThrowIfNull(hostEcSpki);
        ArgumentNullException.ThrowIfNull(phoneEcSpki);
        ArgumentNullException.ThrowIfNull(serverX25519PublicKey);
        ArgumentNullException.ThrowIfNull(mlKem1024Ciphertext);
        ArgumentNullException.ThrowIfNull(requestId);

        if (purpose is not ("pairing" or "reconnect"))
            throw new ArgumentException("Unsupported PQ handshake purpose.", nameof(purpose));
        if (clientNonce.Length != 32 || serverNonce.Length != 32)
            throw new CryptographicException("PQ handshake nonces must be exactly 32 bytes.");
        if (!MlDsa87Signature.IsValidPublicKey(hostPqcPublicKey) ||
            !MlDsa87Signature.IsValidPublicKey(phonePqcPublicKey))
            throw new CryptographicException("PQ handshake contains an invalid ML-DSA-87 public key.");
        if (hostEcSpki.Length is 0 or > 4096 || phoneEcSpki.Length is 0 or > 4096)
            throw new CryptographicException("PQ handshake classical transport identity is outside protocol limits.");
        if (serverX25519PublicKey.Length != HybridKemExchange.X25519KeyBytes || mlKem1024Ciphertext.Length != HybridKemExchange.MlKem1024CiphertextBytes)
            throw new CryptographicException("PQ handshake hybrid KEM parameters have invalid lengths.");
        if (requestId.Length > 128)
            throw new CryptographicException("PQ handshake request identifier exceeds protocol limits.");

        return EncodeCanonicalFields(
            Domain,
            Encoding.UTF8.GetBytes(purpose),
            clientNonce,
            serverNonce,
            hostPqcPublicKey,
            phonePqcPublicKey,
            hostEcSpki,
            phoneEcSpki,
            serverX25519PublicKey,
            mlKem1024Ciphertext,
            Encoding.UTF8.GetBytes(requestId));
    }

    // Kept internal so the .NET and Android suites can assert the same fixed byte-level
    // golden vector independently of provider-specific ML-DSA key-generation behavior.
    internal static byte[] EncodeCanonicalFields(params byte[][] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        using var output = new MemoryStream();
        foreach (byte[] field in fields)
        {
            ArgumentNullException.ThrowIfNull(field);
            WriteField(output, field);
        }
        return output.ToArray();
    }

    private static void WriteField(Stream output, byte[] value)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, checked((uint)value.Length));
        output.Write(length);
        output.Write(value);
    }
}
