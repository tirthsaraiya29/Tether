using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Agreement.JPake;
using Org.BouncyCastle.Math;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_016_PakePairingTests
{
    private sealed class Fixture : IDisposable
    {
        public PairingManager Manager { get; }
        public WindowsIdentity Identity { get; }
        public TrustStore Trust { get; }
        public DeviceManager Devices { get; }
        public ECDsa PhoneKey { get; }
        public string PhoneSpki { get; }
        public string PhoneFingerprint { get; }
        public byte[] PhonePqcSeed { get; private set; } = Array.Empty<byte>();
        public byte[] PhonePqcPublicKey { get; private set; } = Array.Empty<byte>();
        public string Dir { get; }

        public Fixture()
        {
            var logger = new TestLogger();
            Dir = Path.Combine(Path.GetTempPath(), "tether_pake_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Trust = new TrustStore(logger, Dir);
            Devices = new DeviceManager(logger, Trust);
            Identity = WindowsIdentity.CreateForTesting(logger);
            Manager = new PairingManager(new InMemoryEventBus(logger), logger, Identity, Devices,
                throttleStatePath: Path.Combine(Dir, "pairing_throttle.json"))
            {
                CapabilityApprover = requested => requested.Contains("FILES", StringComparer.OrdinalIgnoreCase) ? new[] { "FILES" } : Array.Empty<string>(),
            };

            PhoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            PhoneSpki = Convert.ToBase64String(PhoneKey.ExportSubjectPublicKeyInfo());
            PhoneFingerprint = TrustStore.ComputeFingerprintOrNull(PhoneSpki)!;
            PhonePqcSeed = MlDsa87Signature.GenerateSeed();
            PhonePqcPublicKey = MlDsa87Signature.GetPublicKey(PhonePqcSeed);
        }

        public (PendingPairing pending, HandshakeResponse response) Begin(string pakeVersion = PakeProtocol.Version)
        {
            var (pending, response, _) = Manager.CreatePairingResponse(
                Identity.DeviceId,
                Identity.DeviceName,
                Identity.GetPublicKeySpkiBase64(),
                "FILES,NOTIFICATIONS,MEDIA",
                PhoneSpki,
                "Test Phone",
                Encoding.UTF8.GetBytes("HANDSHAKE_INIT"),
                "FILES",
                "test-source",
                pakeVersion,
                pqc: true,
                hybridX25519Pub: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                hybridMlKem1024Ct: Convert.ToBase64String(RandomNumberGenerator.GetBytes(1568)),
                phonePqcPublicKeyBase64: Convert.ToBase64String(PhonePqcPublicKey),
                clientNonce: RandomNumberGenerator.GetBytes(32));
            return (pending, response);
        }

        public void Dispose()
        {
            PhoneKey.Dispose();
            CryptographicOperations.ZeroMemory(PhonePqcSeed);
            Identity.Dispose();
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    private sealed class PhonePeer : IDisposable
    {
        private readonly Fixture _fixture;
        private readonly string _pin;
        public JPakeParticipant Participant { get; private set; } = null!;
        public JPakeRound1Payload Round1 { get; private set; } = null!;
        public JPakeRound2Payload? Round2 { get; private set; }
        public BigInteger KeyingMaterial { get; private set; } = null!;
        public byte[] AuthKey { get; private set; } = Array.Empty<byte>();
        public string ParticipantId { get; }

        public PhonePeer(Fixture fixture, string pin, string? participantId = null)
        {
            _fixture = fixture;
            _pin = pin;
            ParticipantId = participantId ?? PakeProtocol.PhoneParticipantId(fixture.PhoneFingerprint);
        }

        public PakeRound1Wire BuildRound1()
        {
            Participant = PakeProtocol.CreateParticipant(ParticipantId, _pin);
            Round1 = Participant.CreateRound1PayloadToSend();
            return PakeProtocol.ToWire(Round1);
        }

        public void ValidateServerRound1AndCreateRound2(PakeRound1Wire serverRound1)
        {
            Participant.ValidateRound1PayloadReceived(PakeProtocol.FromWire(serverRound1));
            Round2 = Participant.CreateRound2PayloadToSend();
        }

        public string SignPqc() => Convert.ToBase64String(MlDsa87Signature.Sign(_fixture.PhonePqcSeed, AuthKey));

        public (PakeRound2Wire round2, PakeRound3Wire round3, string signature) Complete(
            PakeRound2Wire serverRound2,
            byte[] transcriptHash,
            string requestId)
        {
            Participant.ValidateRound2PayloadReceived(PakeProtocol.FromWire(serverRound2));
            KeyingMaterial = Participant.CalculateKeyingMaterial();
            JPakeRound3Payload round3 = Participant.CreateRound3PayloadToSend(KeyingMaterial);

            byte[] winSpkiDer = Convert.FromBase64String(_fixture.Identity.GetPublicKeySpkiBase64());
            byte[] phoneSpkiDer = Convert.FromBase64String(_fixture.PhoneSpki);
            AuthKey = PakeProtocol.DeriveAuthKey(KeyingMaterial, transcriptHash, requestId, winSpkiDer, phoneSpkiDer);

            byte[] signature = _fixture.PhoneKey.SignData(AuthKey, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);

            return (PakeProtocol.ToWire(Round2!), PakeProtocol.ToWire(round3), Convert.ToBase64String(signature));
        }

        public void Dispose() { }
    }

    private static byte[] ServerProof(byte[] authKey, Fixture fixture)
    {
        using var mac = new HMACSHA256(authKey);
        using var ms = new MemoryStream();
        ms.Write(Encoding.UTF8.GetBytes("SERVER-OK"));
        ms.Write(authKey);
        ms.Write(Convert.FromBase64String(fixture.Identity.GetPublicKeySpkiBase64()));
        ms.Write(Convert.FromBase64String(fixture.PhoneSpki));
        return mac.ComputeHash(ms.ToArray());
    }

    [Fact]
    public void PromotingExistingUnpairedDevice_RefreshesAuthenticatedIdentityKeys()
    {
        using var fixture = new Fixture();

        var placeholder = fixture.Devices.GetOrAddUnpairedDevice(
            fixture.PhoneFingerprint, "Discovered Phone", fixture.PhoneSpki,
            Array.Empty<string>(), Convert.ToBase64String(fixture.PhonePqcPublicKey));
        placeholder.PublicKeySpkiBase64 = "";
        placeholder.PqcPublicKeyBase64 = "";

        var promoted = fixture.Devices.PromoteToPaired(
            fixture.PhoneFingerprint, "Test Phone", fixture.PhoneSpki,
            new[] { "NOTIFICATIONS", "MEDIA" },
            Convert.ToBase64String(fixture.PhonePqcPublicKey));

        Assert.Equal(fixture.PhoneSpki, promoted.PublicKeySpkiBase64);
        Assert.Equal(Convert.ToBase64String(fixture.PhonePqcPublicKey), promoted.PqcPublicKeyBase64);
        Assert.Equal(DeviceTrustState.Paired, promoted.TrustState);
        Assert.Equal(fixture.PhoneSpki, Assert.Single(fixture.Trust.All()).PublicKeySpkiBase64);
    }

    [Fact]
    public void FreshPairing_StoresBothClassicalAndPqcIdentityKeys()
    {
        using var fixture = new Fixture();

        var paired = fixture.Devices.PromoteToPaired(
            fixture.PhoneFingerprint, "Test Phone", fixture.PhoneSpki,
            new[] { "NOTIFICATIONS", "MEDIA" },
            Convert.ToBase64String(fixture.PhonePqcPublicKey));

        Assert.Equal(fixture.PhoneSpki, paired.PublicKeySpkiBase64);
        Assert.Equal(Convert.ToBase64String(fixture.PhonePqcPublicKey), paired.PqcPublicKeyBase64);
        Assert.Equal(fixture.PhoneSpki, Assert.Single(fixture.Trust.All()).PublicKeySpkiBase64);
    }

    [Fact]
    public void DiscoveryRefresh_CannotReplaceKeysOnPairedDevice()
    {
        using var fixture = new Fixture();

        var paired = fixture.Devices.PromoteToPaired(
            fixture.PhoneFingerprint, "Test Phone", fixture.PhoneSpki,
            new[] { "NOTIFICATIONS", "MEDIA" },
            Convert.ToBase64String(fixture.PhonePqcPublicKey));

        using var replacementKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] replacementPqcSeed = MlDsa87Signature.GenerateSeed();
        try
        {
            fixture.Devices.GetOrAddUnpairedDevice(
                fixture.PhoneFingerprint, "Untrusted Rename",
                Convert.ToBase64String(replacementKey.ExportSubjectPublicKeyInfo()),
                new[] { "WINDOWS_ADMIN" }, Convert.ToBase64String(MlDsa87Signature.GetPublicKey(replacementPqcSeed)));

            Assert.Equal(fixture.PhoneSpki, paired.PublicKeySpkiBase64);
            Assert.Equal(Convert.ToBase64String(fixture.PhonePqcPublicKey), paired.PqcPublicKeyBase64);
            Assert.Equal("Test Phone", paired.DisplayName);
            Assert.DoesNotContain("WINDOWS_ADMIN", paired.Capabilities);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(replacementPqcSeed);
        }
    }

    [Fact]
    public void DefaultPairingGrants_DoNotIncludeFileOrApplicationExecution()
    {
        var granted = PairingManager.ResolveGrantedCapabilities(
            "FILES,APP_LAUNCH,MEDIA,NOTIFICATIONS",
            Array.Empty<string>());

        Assert.Contains("MEDIA", granted);
        Assert.Contains("NOTIFICATIONS", granted);
        Assert.DoesNotContain("FILES", granted);
        Assert.DoesNotContain("APP_LAUNCH", granted);
    }

    [Fact]
    public void SensitivePairingGrants_AreLimitedToExplicitlyRequestedAndApproved()
    {
        var granted = PairingManager.ResolveGrantedCapabilities(
            "FILES,APP_LAUNCH,TERMINAL",
            new[] { "FILES", "WINDOWS_ADMIN" });

        Assert.Contains("FILES", granted);
        Assert.DoesNotContain("APP_LAUNCH", granted);
        Assert.DoesNotContain("TERMINAL", granted);
        Assert.DoesNotContain("WINDOWS_ADMIN", granted);
    }

    [Fact]
    public void ValidPakePairing_ProducesMutualAuthentication()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        Assert.Equal(HandshakeStatus.PairingPending, response.Status);
        Assert.Equal(PakeProtocol.Version, response.PairingProtocol);
        Assert.NotNull(response.PakeRound1);

        var phone = new PhonePeer(fixture, pending.Pin);
        var clientRound1 = phone.BuildRound1();

        Assert.True(fixture.Manager.TryProcessPakeRound1(
            pending.RequestId, clientRound1, out var serverRound2, out _, out _, out string reason), reason);
        phone.ValidateServerRound1AndCreateRound2(response.PakeRound1!);
        var (clientRound2, clientRound3, signature) = phone.Complete(serverRound2!, pending.TranscriptHash, pending.RequestId);

        var completion = fixture.Manager.CompletePake(pending.RequestId, clientRound2, clientRound3, signature, phone.SignPqc());

        Assert.True(completion.Success, completion.Reason);
        Assert.NotNull(completion.ServerRound3);
        Assert.True(completion.GrantedCapabilities.Contains("FILES"));

        // Client-side key confirmation and mutual server proof.
        phone.Participant.ValidateRound3PayloadReceived(PakeProtocol.FromWire(completion.ServerRound3!), phone.KeyingMaterial);
        Assert.Equal(Convert.ToBase64String(ServerProof(phone.AuthKey, fixture)), completion.WinProofBase64);
        Assert.True(MlDsa87Signature.Verify(
            fixture.Identity.GetPqcPublicKeyBytes(),
            phone.AuthKey,
            Convert.FromBase64String(completion.HostPqcSignatureBase64)));

        // Cryptographic verification alone must not persist trust; the Android-side
        // attestation and authenticated commit acknowledgement are the final phase.
        Assert.Empty(fixture.Trust.All());
        Assert.True(fixture.Manager.CommitVerifiedPairing(completion.RequestId));
        Assert.Single(fixture.Trust.All());
        Assert.NotNull(fixture.Devices.GetByFingerprint(fixture.PhoneFingerprint));
    }

    [Fact]
    public void WrongPin_IsRejectedOnline_AndRetryWithCorrectPinSucceeds()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        // A wrong PIN is rejected online at round 2, where the password is bound, and counts as
        // a failed attempt. The client cannot validate the server round 2 and cannot produce a
        // key-confirmation MAC.
        var wrongPhone = new PhonePeer(fixture, "000000");
        var wrongRound1 = wrongPhone.BuildRound1();
        Assert.True(fixture.Manager.TryProcessPakeRound1(
            pending.RequestId, wrongRound1, out var serverRound2, out _, out _, out _));
        wrongPhone.ValidateServerRound1AndCreateRound2(response.PakeRound1!);
        var (wrongR2, wrongR3, wrongSig) = wrongPhone.Complete(
            serverRound2!, pending.TranscriptHash, pending.RequestId);

        var failed = fixture.Manager.CompletePake(pending.RequestId, wrongR2, wrongR3, wrongSig, wrongPhone.SignPqc());
        Assert.False(failed.Success);
        Assert.NotNull(failed.RetryRound1);
        Assert.Equal(PairingManager.MaxFailedAttempts - 1, failed.RemainingAttempts);
        Assert.Empty(fixture.Trust.All());

        // Retry with the same request and PIN, fresh PAKE exchange.
        var correctPhone = new PhonePeer(fixture, pending.Pin);
        var correctRound1 = correctPhone.BuildRound1();
        Assert.True(fixture.Manager.TryProcessPakeRound1(
            pending.RequestId, correctRound1, out var retryServerRound2, out _, out _, out _));
        correctPhone.ValidateServerRound1AndCreateRound2(failed.RetryRound1!);
        var (r2, r3, sig) = correctPhone.Complete(retryServerRound2!, pending.TranscriptHash, pending.RequestId);

        var success = fixture.Manager.CompletePake(pending.RequestId, r2, r3, sig, correctPhone.SignPqc());
        Assert.True(success.Success, success.Reason);
        Assert.Empty(fixture.Trust.All());
        Assert.True(fixture.Manager.CommitVerifiedPairing(success.RequestId));
        Assert.Single(fixture.Trust.All());
    }

    [Fact]
    public void RepeatedWrongPin_ExhaustsAttemptsAndInvalidatesRequest()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        PakeRound1Wire serverRound1 = response.PakeRound1!;
        for (int attempt = 0; attempt < PairingManager.MaxFailedAttempts; attempt++)
        {
            var phone = new PhonePeer(fixture, "999999");
            var r1 = phone.BuildRound1();
            Assert.True(fixture.Manager.TryProcessPakeRound1(
                pending.RequestId, r1, out var wrongServerRound2, out _, out _, out _));
            phone.ValidateServerRound1AndCreateRound2(serverRound1);

            var (wrongR2, wrongR3, wrongSig) = phone.Complete(
                wrongServerRound2!, pending.TranscriptHash, pending.RequestId);
            var completion = fixture.Manager.CompletePake(pending.RequestId, wrongR2, wrongR3, wrongSig, phone.SignPqc());

            Assert.False(completion.Success);
            if (attempt < PairingManager.MaxFailedAttempts - 1)
            {
                Assert.NotNull(completion.RetryRound1);
                serverRound1 = completion.RetryRound1!;
            }
            else
            {
                Assert.Null(completion.RetryRound1);
            }
        }

        Assert.Empty(fixture.Trust.All());

        // The request is gone; a PAKE round 1 for it can no longer be processed.
        var latePhone = new PhonePeer(fixture, "999999");
        var lateR1 = latePhone.BuildRound1();
        Assert.False(fixture.Manager.TryProcessPakeRound1(pending.RequestId, lateR1, out _, out _, out _, out _));
    }

    [Fact]
    public void LegacyClientWithoutPake_IsDenied()
    {
        using var fixture = new Fixture();
        var (_, response) = fixture.Begin(pakeVersion: "");

        Assert.Equal(HandshakeStatus.PairingDenied, response.Status);
        Assert.Contains("PAKE", response.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CrossDeviceParticipantSubstitution_IsRejected()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        var impostor = new PhonePeer(fixture, pending.Pin, "TETHER-PHONE:OTHER-DEVICE");
        var r1 = impostor.BuildRound1();

        Assert.False(fixture.Manager.TryProcessPakeRound1(pending.RequestId, r1, out _, out _, out _, out string reason));
        Assert.Contains("identity mismatch", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ModifiedPakeRound1_IsRejected()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        var phone = new PhonePeer(fixture, pending.Pin);
        var r1 = phone.BuildRound1();
        var tampered = r1 with { Zkp1 = new[] { r1.Gx1, r1.Zkp1[1] } };

        Assert.False(fixture.Manager.TryProcessPakeRound1(pending.RequestId, tampered, out _, out _, out _, out _));
    }

    [Fact]
    public void ConcealedPin_DoesNotAppearInThePairingTranscript()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        var phone = new PhonePeer(fixture, pending.Pin);
        var r1 = phone.BuildRound1();
        Assert.True(fixture.Manager.TryProcessPakeRound1(pending.RequestId, r1, out var serverR2, out _, out _, out _));
        phone.ValidateServerRound1AndCreateRound2(response.PakeRound1!);
        var (r2, r3, sig) = phone.Complete(serverR2!, pending.TranscriptHash, pending.RequestId);

        // The PIN is not transmitted and cannot be found in any exchanged value.
        string transcript = string.Join("\n",
            System.Text.Json.JsonSerializer.Serialize(response.PakeRound1),
            System.Text.Json.JsonSerializer.Serialize(r1),
            System.Text.Json.JsonSerializer.Serialize(serverR2),
            System.Text.Json.JsonSerializer.Serialize(r2),
            System.Text.Json.JsonSerializer.Serialize(r3),
            sig);

        Assert.DoesNotContain(pending.Pin, transcript);
    }

    [Fact]
    public void ConcurrentCompletion_SucceedsAtMostOnce()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        var phone = new PhonePeer(fixture, pending.Pin);
        var r1 = phone.BuildRound1();
        Assert.True(fixture.Manager.TryProcessPakeRound1(pending.RequestId, r1, out var serverR2, out _, out _, out _));
        phone.ValidateServerRound1AndCreateRound2(response.PakeRound1!);
        var (r2, r3, sig) = phone.Complete(serverR2!, pending.TranscriptHash, pending.RequestId);

        var results = new PairingCompletion[8];
        Parallel.For(0, 8, i =>
        {
            results[i] = fixture.Manager.CompletePake(pending.RequestId, r2, r3, sig, phone.SignPqc());
        });

        int successes = results.Count(r => r.Success);
        Assert.True(successes == 1,
            string.Join(" | ", results.Select(r => $"{r.Success}:{r.Reason}")));
    }

    [Fact]
    public void ReplayedRound1_AfterSuccessfulPairing_IsRejected()
    {
        using var fixture = new Fixture();
        var (pending, response) = fixture.Begin();

        var phone = new PhonePeer(fixture, pending.Pin);
        var r1 = phone.BuildRound1();
        Assert.True(fixture.Manager.TryProcessPakeRound1(pending.RequestId, r1, out var serverR2, out _, out _, out _));
        phone.ValidateServerRound1AndCreateRound2(response.PakeRound1!);
        var (r2, r3, sig) = phone.Complete(serverR2!, pending.TranscriptHash, pending.RequestId);
        var completion = fixture.Manager.CompletePake(pending.RequestId, r2, r3, sig, phone.SignPqc());
        Assert.True(completion.Success);
        Assert.Empty(fixture.Trust.All());
        Assert.False(fixture.Manager.TryProcessPakeRound1(pending.RequestId, new PhonePeer(fixture, pending.Pin).BuildRound1(), out _, out _, out _, out _));
        Assert.True(fixture.Manager.CommitVerifiedPairing(completion.RequestId));

        var replayPhone = new PhonePeer(fixture, pending.Pin);
        var replayedR1 = replayPhone.BuildRound1();
        Assert.False(fixture.Manager.TryProcessPakeRound1(pending.RequestId, replayedR1, out _, out _, out _, out _));
    }
}
