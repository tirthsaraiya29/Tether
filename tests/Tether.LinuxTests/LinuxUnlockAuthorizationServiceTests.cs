using System;
using System.Security.Cryptography;
using System.Text;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Trust;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxUnlockAuthorizationServiceTests
{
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
            out string reason), reason);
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
            out _));
    }
}
