using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxUnlockAuthorizationServiceTests
{
    private static readonly byte[] PqcSeed = MlDsa87Signature.GenerateSeed();
    private static readonly string PqcPublicKeyBase64 = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(PqcSeed));

    private static string SignPqc(string fingerprint, string requestId, string challenge, long timestamp)
    {
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-v3-MLDSA87:{fingerprint}:{requestId}:{challenge}:{timestamp}");
        try { return Convert.ToBase64String(MlDsa87Signature.Sign(PqcSeed, transcript)); }
        finally { CryptographicOperations.ZeroMemory(transcript); }
    }
    [Fact]
    public void BiometricProof_AuthorizesExactlyOnceForTheIssuingSession()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unlock = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string unlockSpki = Convert.ToBase64String(unlock.ExportSubjectPublicKeyInfo());
        const string fingerprint = "AA:BB:CC:DD";
        const string sessionId = "session-a";
        const string requestId = "unlock-1";

        var service = new LinuxUnlockAuthorizationService();
        string challenge = Assert.IsType<string>(service.IssueChallenge(sessionId, fingerprint, requestId));
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"{LinuxUnlockAuthorizationService.UnlockTranscriptDomain}:{fingerprint}:{requestId}:{challenge}:{timestamp}");
        byte[] signature = unlock.SignData(
            transcript,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        string proof = Convert.ToBase64String(signature);

        Assert.True(service.TryAuthorize(
            sessionId,
            fingerprint,
            requestId,
            challenge,
            proof,
            timestamp,
            unlockSpki,
            identitySpki,
            PqcPublicKeyBase64,
            SignPqc(fingerprint, requestId, challenge, timestamp),
            out string reason), reason);

        Assert.False(service.TryAuthorize(
            sessionId,
            fingerprint,
            requestId,
            challenge,
            proof,
            timestamp,
            unlockSpki,
            identitySpki,
            PqcPublicKeyBase64,
            SignPqc(fingerprint, requestId, challenge, timestamp),
            out _));
    }

    [Fact]
    public void BiometricProof_CannotBeUsedFromAnotherSession()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unlock = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string unlockSpki = Convert.ToBase64String(unlock.ExportSubjectPublicKeyInfo());
        const string fingerprint = "AA:BB:CC:DD";
        const string requestId = "unlock-2";

        var service = new LinuxUnlockAuthorizationService();
        string challenge = Assert.IsType<string>(service.IssueChallenge("session-a", fingerprint, requestId));
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"{LinuxUnlockAuthorizationService.UnlockTranscriptDomain}:{fingerprint}:{requestId}:{challenge}:{timestamp}");
        string proof = Convert.ToBase64String(unlock.SignData(
            transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

        Assert.False(service.TryAuthorize(
            "session-b",
            fingerprint,
            requestId,
            challenge,
            proof,
            timestamp,
            unlockSpki,
            identitySpki,
            PqcPublicKeyBase64,
            SignPqc(fingerprint, requestId, challenge, timestamp),
            out _));

        // A wrong-session attempt does not consume another session's pending challenge.
        Assert.True(service.TryAuthorize(
            "session-a",
            fingerprint,
            requestId,
            challenge,
            proof,
            timestamp,
            unlockSpki,
            identitySpki,
            PqcPublicKeyBase64,
            SignPqc(fingerprint, requestId, challenge, timestamp),
            out string reason), reason);
    }

    [Fact]
    public void MissingPqcProof_IsRejectedEvenWithValidBiometricProof()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unlock = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string unlockSpki = Convert.ToBase64String(unlock.ExportSubjectPublicKeyInfo());
        const string fingerprint = "AA:BB:CC:DD";
        const string requestId = "unlock-no-pqc";
        var service = new LinuxUnlockAuthorizationService();
        string challenge = service.IssueChallenge("session-a", fingerprint, requestId)!;
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-v3-MLDSA87:{fingerprint}:{requestId}:{challenge}:{timestamp}");
        string proof = Convert.ToBase64String(unlock.SignData(
            transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

        Assert.False(service.TryAuthorize(
            "session-a", fingerprint, requestId, challenge, proof, timestamp,
            unlockSpki, identitySpki, PqcPublicKeyBase64, "", out string reason));
        Assert.Contains("post-quantum", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, service.PendingCount);
    }

    [Fact]
    public void IdentityKeyCannotBeReusedAsTheBiometricUnlockKey()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());

        Assert.False(LinuxUnlockAuthorizationService.IsValidUnlockPublicKey(identitySpki, identitySpki));
    }

    [Fact]
    public void LegacyLockCapability_DoesNotImplyElevatedPowerOrUnlock()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string fingerprint = LinuxTrustStore.ComputeFingerprintOrNull(identitySpki)!;
        var record = new TrustedPhoneRecord
        {
            DeviceId = fingerprint,
            DisplayName = "Legacy Phone",
            PublicKeySpkiBase64 = identitySpki,
            Fingerprint = fingerprint,
            Capabilities = new System.Collections.Generic.List<string> { "LOCK" },
            PairedAtUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow
        };

        LinuxDevice device = LinuxDevice.FromRecord(record);

        Assert.Contains("LOCK", device.Capabilities);
        Assert.DoesNotContain("POWER_ELEVATED", device.Capabilities);
        Assert.DoesNotContain("LINUX_ADMIN", device.Capabilities);
    }

    [Fact]
    public void OutOfRangeTimestamp_IsRejectedWithoutThrowing()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unlock = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string unlockSpki = Convert.ToBase64String(unlock.ExportSubjectPublicKeyInfo());
        var service = new LinuxUnlockAuthorizationService();
        string challenge = service.IssueChallenge("session-a", "AA:BB", "unlock-range")!;

        bool accepted = service.TryAuthorize(
            "session-a", "AA:BB", "unlock-range", challenge, "AA==", long.MaxValue,
            unlockSpki, identitySpki, PqcPublicKeyBase64,
            SignPqc("AA:BB", "unlock-range", challenge, long.MaxValue), out string reason);

        Assert.False(accepted);
        Assert.True(reason.Contains("timestamp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, service.PendingCount);
    }

    [Fact]
    public void ConcurrentChallengeIssuance_NeverExceedsCapacity()
    {
        var service = new LinuxUnlockAuthorizationService();
        int issued = 0;

        Parallel.For(0, LinuxUnlockAuthorizationService.MaxPendingChallenges * 4, i =>
        {
            if (service.IssueChallenge("session-a", "AA:BB", $"unlock-{i}") != null)
                Interlocked.Increment(ref issued);
        });

        Assert.Equal(LinuxUnlockAuthorizationService.MaxPendingChallenges, issued);
        Assert.Equal(LinuxUnlockAuthorizationService.MaxPendingChallenges, service.PendingCount);
    }

    [Fact]
    public void UnlockChallenge_IsBoundToFingerprintAndExpires()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var unlock = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string identitySpki = Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
        string unlockSpki = Convert.ToBase64String(unlock.ExportSubjectPublicKeyInfo());
        const string fingerprint = "AA:BB:CC:DD";
        const string requestId = "unlock-3";

        var service = new LinuxUnlockAuthorizationService();
        string challenge = Assert.IsType<string>(service.IssueChallenge(
            "session-a", fingerprint, requestId, DateTimeOffset.UtcNow.AddMinutes(-1)));
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"{LinuxUnlockAuthorizationService.UnlockTranscriptDomain}:{fingerprint}:{requestId}:{challenge}:{timestamp}");
        string proof = Convert.ToBase64String(unlock.SignData(
            transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

        Assert.False(service.TryAuthorize(
            "session-a",
            fingerprint,
            requestId,
            challenge,
            proof,
            timestamp,
            unlockSpki,
            identitySpki,
            PqcPublicKeyBase64,
            SignPqc(fingerprint, requestId, challenge, timestamp),
            out _));
    }
}
