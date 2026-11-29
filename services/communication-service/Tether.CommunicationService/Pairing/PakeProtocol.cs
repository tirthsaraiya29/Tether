using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;

namespace Tether.CommunicationService.Pairing;

/// <summary>
/// Wire encoding and key derivation for the J-PAKE password-authenticated key exchange
/// (RFC 8236), using the maintained BouncyCastle implementation. J-PAKE is used with the
/// short human-entered PIN; a captured transcript cannot be checked against PIN guesses
/// offline, which PBKDF2-based proof-of-PIN could not provide.
/// </summary>
public static class PakeProtocol
{
    public const string Version = "JPAKE-v1";
    public const string AuthKeyDomain = "TETHER-PAIRING-JPAKE-v4";

    private static readonly JPakePrimeOrderGroup Group = JPakePrimeOrderGroups.NIST_3072;

    public static string ServerParticipantId(string windowsFingerprint) => "TETHER-WINDOWS:" + windowsFingerprint;
    public static string PhoneParticipantId(string phoneFingerprint) => "TETHER-PHONE:" + phoneFingerprint;

    public static JPakeParticipant CreateParticipant(string participantId, string pin)
    {
        char[] password = pin.Trim().ToCharArray();
        return new JPakeParticipant(participantId, password, Group, new Sha256Digest(), new SecureRandom());
    }

    public static PakeRound1Wire ToWire(JPakeRound1Payload payload) => new()
    {
        ParticipantId = payload.ParticipantId,
        Gx1 = Encode(payload.Gx1),
        Gx2 = Encode(payload.Gx2),
        Zkp1 = payload.KnowledgeProofForX1.Select(Encode).ToArray(),
        Zkp2 = payload.KnowledgeProofForX2.Select(Encode).ToArray(),
    };

    public static JPakeRound1Payload FromWire(PakeRound1Wire wire) => new(
        wire.ParticipantId,
        Decode(wire.Gx1),
        Decode(wire.Gx2),
        wire.Zkp1.Select(Decode).ToArray(),
        wire.Zkp2.Select(Decode).ToArray());

    public static PakeRound2Wire ToWire(JPakeRound2Payload payload) => new()
    {
        ParticipantId = payload.ParticipantId,
        A = Encode(payload.A),
        ZkpX2s = payload.KnowledgeProofForX2s.Select(Encode).ToArray(),
    };

    public static JPakeRound2Payload FromWire(PakeRound2Wire wire) => new(
        wire.ParticipantId,
        Decode(wire.A),
        wire.ZkpX2s.Select(Decode).ToArray());

    public static PakeRound3Wire ToWire(JPakeRound3Payload payload) => new()
    {
        ParticipantId = payload.ParticipantId,
        // BouncyCastle represents the MAC tag as new BigInteger(macBytes), so it is signed.
        // Preserve the two's-complement representation exactly; an unsigned re-encoding would
        // flip roughly half of all tags and make key confirmation fail at random.
        MacTag = Convert.ToBase64String(payload.MacTag.ToByteArray()),
    };

    public static JPakeRound3Payload FromWire(PakeRound3Wire wire) => new(
        wire.ParticipantId,
        new BigInteger(Convert.FromBase64String(wire.MacTag)));

    /// <summary>
    /// Derives the pairing authentication key from the PAKE keying material and the pairing
    /// transcript. The PIN is never an input to this KDF and never appears in the transcript.
    /// </summary>
    public static byte[] DeriveAuthKey(
        BigInteger keyingMaterial,
        byte[] transcriptHash,
        string requestId,
        byte[] windowsSpkiDer,
        byte[] phoneSpkiDer)
    {
        // The J-PAKE keying material is a full group element; compress it with SHA-256 to a fixed
        // HMAC key. The transcript binding below provides domain separation.
        byte[] fullKm = BigIntegers.AsUnsignedByteArray(keyingMaterial);
        byte[] km = SHA256.HashData(fullKm);
        CryptographicOperations.ZeroMemory(fullKm);
        try
        {
            using var hmac = new HMACSHA256(km);
            using var ms = new System.IO.MemoryStream();
            ms.Write(Encoding.UTF8.GetBytes(AuthKeyDomain));
            ms.Write(transcriptHash);
            ms.Write(Encoding.UTF8.GetBytes(requestId));
            ms.Write(windowsSpkiDer);
            ms.Write(phoneSpkiDer);
            return hmac.ComputeHash(ms.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(km);
        }
    }

    private static string Encode(BigInteger value) =>
        Convert.ToBase64String(BigIntegers.AsUnsignedByteArray(value));

    private static BigInteger Decode(string value) =>
        new(1, Convert.FromBase64String(value));
}

public sealed record PakeRound1Wire
{
    [JsonPropertyName("participantId")] public string ParticipantId { get; init; } = "";
    [JsonPropertyName("gx1")] public string Gx1 { get; init; } = "";
    [JsonPropertyName("gx2")] public string Gx2 { get; init; } = "";
    [JsonPropertyName("zkp1")] public string[] Zkp1 { get; init; } = Array.Empty<string>();
    [JsonPropertyName("zkp2")] public string[] Zkp2 { get; init; } = Array.Empty<string>();
}

public sealed record PakeRound2Wire
{
    [JsonPropertyName("participantId")] public string ParticipantId { get; init; } = "";
    [JsonPropertyName("a")] public string A { get; init; } = "";
    [JsonPropertyName("zkpX2s")] public string[] ZkpX2s { get; init; } = Array.Empty<string>();
}

public sealed record PakeRound3Wire
{
    [JsonPropertyName("participantId")] public string ParticipantId { get; init; } = "";
    [JsonPropertyName("macTag")] public string MacTag { get; init; } = "";
}
