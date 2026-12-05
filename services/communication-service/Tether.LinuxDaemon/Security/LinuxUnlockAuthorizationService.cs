using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Tether.Shared.Security;

namespace Tether.LinuxDaemon.Security;

/// <summary>
/// Session-bound, single-use authorization for phone-triggered Linux unlock.
/// The phone must provide an ML-DSA-87 identity proof and a fresh signature from its distinct biometric-gated unlock key.
/// </summary>
public sealed class LinuxUnlockAuthorizationService
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ProofMaxAge = TimeSpan.FromSeconds(60);
    public const int MaxPendingChallenges = 256;
    public const string UnlockTranscriptDomain = "TETHER-UNLOCK-v3-MLDSA87";
    public const string EnrollTranscriptDomain = "TETHER-UNLOCK-ENROLL-v2-MLDSA87";

    private sealed record PendingChallenge(
        string DeviceFingerprint,
        byte[] Nonce,
        DateTimeOffset ExpiresUtc);

    private readonly ConcurrentDictionary<string, PendingChallenge> _pending = new(StringComparer.Ordinal);
    private readonly object _challengeCreationGate = new();
    private static string Key(string sessionId, string requestId) => sessionId + "\n" + requestId;

    public string? IssueChallenge(string sessionId, string deviceFingerprint, string requestId, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(deviceFingerprint) ||
            string.IsNullOrWhiteSpace(requestId) || requestId.Length > 64 || deviceFingerprint.Length > 256)
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_challengeCreationGate)
        {
            foreach (var item in _pending.Where(kv => kv.Value.ExpiresUtc <= now).ToArray())
                _pending.TryRemove(item.Key, out _);

            if (_pending.Count >= MaxPendingChallenges) return null;

            byte[] nonce = RandomNumberGenerator.GetBytes(32);
            if (!_pending.TryAdd(Key(sessionId, requestId),
                new PendingChallenge(new string(deviceFingerprint), nonce, now.Add(ChallengeLifetime))))
            {
                CryptographicOperations.ZeroMemory(nonce);
                return null;
            }

            return Convert.ToBase64String(nonce);
        }
    }

    public bool TryAuthorize(
        string sessionId,
        string deviceFingerprint,
        string requestId,
        string challengeBase64,
        string proofBase64,
        long timestampMs,
        string unlockPublicKeySpkiBase64,
        string identityPublicKeySpkiBase64,
        string phonePqcPublicKeyBase64,
        string pqcProofBase64,
        out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(phonePqcPublicKeyBase64) ||
            phonePqcPublicKeyBase64.Length > 4096 ||
            string.IsNullOrWhiteSpace(pqcProofBase64) || pqcProofBase64.Length > 8192)
        {
            reason = "Missing or oversized post-quantum unlock proof";
            return false;
        }

        if (!IsValidUnlockPublicKey(unlockPublicKeySpkiBase64, identityPublicKeySpkiBase64))
        {
            reason = "No enrolled biometric unlock key, or the unlock key is not distinct from the identity key";
            return false;
        }

        if (!_pending.TryRemove(Key(sessionId, requestId), out var pending))
        {
            reason = "No matching unlock challenge (expired, replayed, or wrong session)";
            return false;
        }

        if (pending.ExpiresUtc <= DateTimeOffset.UtcNow ||
            !string.Equals(pending.DeviceFingerprint, deviceFingerprint, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Unlock challenge expired or belongs to another device";
            return false;
        }

        DateTimeOffset clientTime;
        try
        {
            if (timestampMs <= 0) throw new ArgumentOutOfRangeException(nameof(timestampMs));
            clientTime = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
        }
        catch
        {
            reason = "Invalid unlock proof timestamp";
            return false;
        }

        if (Math.Abs((DateTimeOffset.UtcNow - clientTime).TotalSeconds) > ProofMaxAge.TotalSeconds)
        {
            reason = "Unlock proof timestamp outside freshness window";
            return false;
        }

        byte[] presentedChallenge;
        byte[] signature;
        try
        {
            if (challengeBase64.Length != 44 || proofBase64.Length > 1024)
                throw new FormatException("Unlock proof material is oversized");
            presentedChallenge = Convert.FromBase64String(challengeBase64);
            signature = Convert.FromBase64String(proofBase64);
        }
        catch
        {
            reason = "Malformed unlock proof encoding";
            return false;
        }

        if (presentedChallenge.Length != pending.Nonce.Length ||
            signature.Length == 0 ||
            !CryptographicOperations.FixedTimeEquals(presentedChallenge, pending.Nonce))
        {
            reason = "Unlock challenge mismatch";
            return false;
        }

        byte[] transcript = Encoding.UTF8.GetBytes(
            $"{UnlockTranscriptDomain}:{deviceFingerprint}:{requestId}:{challengeBase64}:{timestampMs}");

        bool biometricProofValid = VerifyEcdsaSignature(unlockPublicKeySpkiBase64, transcript, signature);
        bool pqcProofValid = VerifyMlDsa87Signature(phonePqcPublicKeyBase64, transcript, pqcProofBase64);
        CryptographicOperations.ZeroMemory(transcript);

        if (!biometricProofValid)
        {
            reason = "Biometric unlock proof signature verification failed";
            return false;
        }
        if (!pqcProofValid)
        {
            reason = "Post-quantum ML-DSA-87 unlock proof verification failed";
            return false;
        }

        return true;
    }

    public int PendingCount => _pending.Count;

    public static bool IsValidUnlockPublicKey(string spkiBase64, string? identitySpkiBase64)
    {
        if (string.IsNullOrWhiteSpace(spkiBase64) || spkiBase64.Length > 4096 ||
            string.IsNullOrWhiteSpace(identitySpkiBase64) || identitySpkiBase64.Length > 4096)
            return false;

        try
        {
            using var unlockKey = ECDsa.Create();
            unlockKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(spkiBase64), out _);
            var unlockParameters = unlockKey.ExportParameters(includePrivateParameters: false);
            if (unlockKey.KeySize != 256 ||
                !string.Equals(unlockParameters.Curve.Oid.Value, "1.2.840.10045.3.1.7", StringComparison.Ordinal))
                return false;

            using var identityKey = ECDsa.Create();
            identityKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(identitySpkiBase64), out _);
            var identityParameters = identityKey.ExportParameters(includePrivateParameters: false);
            if (identityKey.KeySize != 256 ||
                !string.Equals(identityParameters.Curve.Oid.Value, "1.2.840.10045.3.1.7", StringComparison.Ordinal))
                return false;

            bool sameX = CryptographicOperations.FixedTimeEquals(unlockParameters.Q.X!, identityParameters.Q.X!);
            bool sameY = CryptographicOperations.FixedTimeEquals(unlockParameters.Q.Y!, identityParameters.Q.Y!);
            return !(sameX && sameY);
        }
        catch { return false; }
    }

    private static bool VerifyMlDsa87Signature(string publicKeyBase64, byte[] data, string signatureBase64)
    {
        try
        {
            byte[] publicKey = Convert.FromBase64String(publicKeyBase64);
            byte[] signature = Convert.FromBase64String(signatureBase64);
            return MlDsa87Signature.Verify(publicKey, data, signature);
        }
        catch
        {
            return false;
        }
    }

    public static bool VerifyEcdsaSignature(string spkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(spkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            return ecdsa.VerifyData(
                data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch { return false; }
    }
}
