using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Tether.Shared.Security;

namespace Tether.CommunicationService.Protocol;

/// <summary>
/// Server-side authorization for phone-triggered workstation unlock. A fresh random challenge is
/// issued per (session, requestId), bound to the authenticated device fingerprint, and consumed
/// exactly once. The phone must provide both a post-quantum ML-DSA identity signature and a signature from its enrolled biometric-gated key within
/// a short freshness window. Client-side biometrics are never treated as authorization.
/// </summary>
public sealed class UnlockAuthorizationService
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ProofMaxAge = TimeSpan.FromSeconds(60);
    public const int MaxPendingChallenges = 256;
    public const int MaxPendingChallengesPerDevice = 4;

    // Bumped when unlock moved from the device identity key to a dedicated biometric-gated key.
    internal const string UnlockTranscriptDomain = "TETHER-UNLOCK-v3-MLDSA87";
    internal const string EnrollTranscriptDomain = "TETHER-UNLOCK-ENROLL-v2-MLDSA87";

    private sealed record PendingChallenge(
        string SessionId,
        string DeviceFingerprint,
        string RequestId,
        byte[] Nonce,
        DateTimeOffset ExpiresUtc);

    private readonly ConcurrentDictionary<string, PendingChallenge> _pending = new(StringComparer.Ordinal);
    private readonly object _challengeCreationGate = new();

    private static string Key(string sessionId, string requestId) => sessionId + "\n" + requestId;

    /// <summary>Issues a single-use challenge. Returns null when the request cannot be authorized.</summary>
    public string? IssueChallenge(string sessionId, string deviceFingerprint, string requestId, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId) ||
            string.IsNullOrWhiteSpace(deviceFingerprint) ||
            string.IsNullOrWhiteSpace(requestId) ||
            requestId.Length > 64 ||
            deviceFingerprint.Length > 256)
        {
            return null;
        }

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        lock (_challengeCreationGate)
        {
            Cleanup(now);
            if (_pending.Count >= MaxPendingChallenges ||
                _pending.Values.Count(p => string.Equals(
                    p.DeviceFingerprint, deviceFingerprint, StringComparison.OrdinalIgnoreCase)) >= MaxPendingChallengesPerDevice)
            {
                return null;
            }

            byte[] nonce = RandomNumberGenerator.GetBytes(32);
            var pending = new PendingChallenge(
                new string(sessionId),
                new string(deviceFingerprint),
                new string(requestId),
                nonce,
                now.Add(ChallengeLifetime));

            if (!_pending.TryAdd(Key(sessionId, requestId), pending))
            {
                CryptographicOperations.ZeroMemory(nonce);
                return null;
            }

            return Convert.ToBase64String(nonce);
        }
    }

    /// <summary>
    /// Consumes the challenge and verifies the phone's signature over the canonical unlock
    /// transcript. The challenge is removed before verification, so duplicate or concurrent
    /// attempts can never succeed twice.
    /// </summary>
    public bool TryAuthorize(
        string sessionId,
        string deviceFingerprint,
        string requestId,
        string challengeBase64,
        string proofBase64,
        long timestampMs,
        string phonePublicKeySpkiBase64,
        string phonePqcPublicKeyBase64,
        string pqcProofBase64,
        out string reason,
        DateTimeOffset? nowUtc = null,
        string? identityPublicKeySpkiBase64 = null)
    {
        reason = "";
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(deviceFingerprint) ||
            string.IsNullOrWhiteSpace(requestId) || string.IsNullOrWhiteSpace(challengeBase64) ||
            string.IsNullOrWhiteSpace(proofBase64) || string.IsNullOrWhiteSpace(phonePublicKeySpkiBase64) ||
            string.IsNullOrWhiteSpace(phonePqcPublicKeyBase64) || string.IsNullOrWhiteSpace(pqcProofBase64))
        {
            reason = "Missing unlock authorization material";
            return false;
        }

        if (!IsValidUnlockPublicKey(phonePublicKeySpkiBase64, identityPublicKeySpkiBase64))
        {
            reason = "No enrolled biometric unlock key, or the unlock key is not distinct from the identity key";
            return false;
        }

        if (!_pending.TryRemove(Key(sessionId, requestId), out var pending))
        {
            reason = "No matching unlock challenge (expired, replayed, or wrong session)";
            return false;
        }

        try
        {
            if (pending.ExpiresUtc <= now)
            {
                reason = "Unlock challenge expired";
                return false;
            }
    
            if (!string.Equals(pending.DeviceFingerprint, deviceFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Unlock challenge belongs to a different device";
                return false;
            }
    
            if (timestampMs <= 0)
            {
                reason = "Missing unlock proof timestamp";
                return false;
            }
    
            DateTimeOffset clientTime;
            try
            {
                clientTime = DateTimeOffset.FromUnixTimeMilliseconds(timestampMs);
            }
            catch (ArgumentOutOfRangeException)
            {
                reason = "Unlock proof timestamp is outside the supported range";
                return false;
            }
    
            if (Math.Abs((now - clientTime).TotalSeconds) > ProofMaxAge.TotalSeconds)
            {
                reason = "Unlock proof timestamp outside freshness window";
                return false;
            }
    
            // A 32-byte nonce encodes to exactly 44 Base64 characters. Bound all attacker-
            // controlled encodings before allocating decoded buffers.
            if (challengeBase64.Length != 44 || proofBase64.Length > 1024 ||
                phonePqcPublicKeyBase64.Length > 4096 || pqcProofBase64.Length > 8192)
            {
                reason = "Unlock proof encoding exceeds protocol limits";
                return false;
            }
    
            byte[] presentedChallenge;
            byte[] signature;
            try
            {
                presentedChallenge = Convert.FromBase64String(challengeBase64);
                signature = Convert.FromBase64String(proofBase64);
            }
            catch (FormatException)
            {
                reason = "Malformed unlock proof encoding";
                return false;
            }
    
            if (signature.Length == 0 || !CryptographicOperations.FixedTimeEquals(presentedChallenge, pending.Nonce))
            {
                reason = "Unlock challenge mismatch";
                return false;
            }
    
            byte[] transcript = Encoding.UTF8.GetBytes(
                $"{UnlockTranscriptDomain}:{deviceFingerprint}:{requestId}:{challengeBase64}:{timestampMs}");
    
            bool biometricProofValid = VerifyEcdsaSignature(phonePublicKeySpkiBase64, transcript, signature);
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
        finally
        {
            CryptographicOperations.ZeroMemory(pending.Nonce);
        }
    }

    /// <summary>
    /// A usable unlock key is a well-formed P-256 SPKI that is not the device identity key.
    /// Enrolling the identity key as the unlock key would silently remove biometric binding.
    /// </summary>
    internal static bool IsValidUnlockPublicKey(string spkiBase64, string? identitySpkiBase64)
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

            // Compare actual EC points, not SPKI strings: alternate valid encodings of the
            // same key must not bypass the distinct biometric-key requirement.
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
        catch
        {
            return false;
        }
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

    internal static bool VerifyEcdsaSignature(string spkiBase64, byte[] data, byte[] signature)
    {
        try
        {
            byte[] spki = Convert.FromBase64String(spkiBase64);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);

            if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return true;
            }

            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    private void Cleanup(DateTimeOffset now)
    {
        foreach (var kvp in _pending)
        {
            if (kvp.Value.ExpiresUtc <= now &&
                _pending.TryRemove(kvp.Key, out var expired))
            {
                CryptographicOperations.ZeroMemory(expired.Nonce);
            }
        }
    }

    public int PendingCount => _pending.Count;
}
