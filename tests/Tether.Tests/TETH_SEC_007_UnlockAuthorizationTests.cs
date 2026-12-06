using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.CommunicationService.Capabilities;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.FileTransfer;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Sessions;
using Tether.CommunicationService.Transport;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Events;
using Tether.Shared.Security;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_007_UnlockAuthorizationTests
{
    private const string SessionId = "session-a";
    private const string DeviceFp = "AA:BB:CC";
    private const string RequestId = "req-0001";

    private static (ECDsa key, string spki) CreatePhoneKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string CreateIdentitySpki()
    {
        using var identity = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(identity.ExportSubjectPublicKeyInfo());
    }

    private static readonly string IdentitySpki = CreateIdentitySpki();
    private static readonly byte[] PqcSeed = MlDsa87Signature.GenerateSeed();
    private static readonly string PqcPublicKeyBase64 = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(PqcSeed));

    private static string SignPqc(string deviceFp, string requestId, string challenge, long timestampMs)
    {
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-v3-MLDSA87:{deviceFp}:{requestId}:{challenge}:{timestampMs}");
        try { return Convert.ToBase64String(MlDsa87Signature.Sign(PqcSeed, transcript)); }
        finally { CryptographicOperations.ZeroMemory(transcript); }
    }


    private static string Sign(ECDsa key, string deviceFp, string requestId, string challenge, long timestampMs)
    {
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-v3-MLDSA87:{deviceFp}:{requestId}:{challenge}:{timestampMs}");
        return Convert.ToBase64String(
            key.SignData(transcript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public void ValidChallengeAndSignature_IsAuthorizedOnce()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool ok = service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out string reason, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.True(ok, reason);
    }

    [Fact]
    public void MissingPqcProof_IsRejectedEvenWithValidBiometricProof()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool accepted = service.TryAuthorize(
            SessionId, DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts,
            spki, PqcPublicKeyBase64, "", out string reason,
            identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(accepted);
        Assert.Contains("Missing unlock authorization material", reason);
        Assert.Equal(1, service.PendingCount);
    }

    [Fact]
    public void ForgedPqcIdentityProof_IsRejectedEvenWithValidBiometricProof()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();
        byte[] attackerSeed = MlDsa87Signature.GenerateSeed();
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-v3-MLDSA87:{DeviceFp}:{RequestId}:{challenge}:{ts}");
        try
        {
            string forgedPqcProof = Convert.ToBase64String(MlDsa87Signature.Sign(attackerSeed, transcript));
            bool accepted = service.TryAuthorize(
                SessionId, DeviceFp, RequestId, challenge,
                Sign(key, DeviceFp, RequestId, challenge, ts), ts,
                spki, PqcPublicKeyBase64, forgedPqcProof, out string reason,
                identityPublicKeySpkiBase64: IdentitySpki);

            Assert.False(accepted);
            Assert.Contains("Post-quantum", reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(attackerSeed);
            CryptographicOperations.ZeroMemory(transcript);
        }
    }

    [Fact]
    public void MissingChallenge_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        long ts = NowMs();

        bool ok = service.TryAuthorize(SessionId, DeviceFp, RequestId, "", "sig", ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, "", ts), out _, identityPublicKeySpkiBase64: IdentitySpki);
        Assert.False(ok);
    }

    [Fact]
    public void ForgedSignature_IsRejected_AndConsumesChallenge()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool forged = service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge,
            Sign(attacker, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);
        Assert.False(forged);

        bool replayAfterFailure = service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);
        Assert.False(replayAfterFailure, "A failed attempt must burn the challenge.");
    }

    [Fact]
    public void ExpiredChallenge_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        var issuedAt = DateTimeOffset.UtcNow.Subtract(UnlockAuthorizationService.ChallengeLifetime).AddSeconds(-1);
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId, issuedAt)!;
        long ts = NowMs();

        bool ok = service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
    }

    [Fact]
    public void StaleTimestamp_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long staleTs = DateTimeOffset.UtcNow.Subtract(UnlockAuthorizationService.ProofMaxAge).AddSeconds(-5)
            .ToUnixTimeMilliseconds();

        bool ok = service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, staleTs), staleTs, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, staleTs), out _, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
    }

    [Fact]
    public void ReplayedProof_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();
        string proof = Sign(key, DeviceFp, RequestId, challenge, ts);

        Assert.True(service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge, proof, ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki));
        Assert.False(service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge, proof, ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki));
    }

    [Fact]
    public void WrongSession_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool ok = service.TryAuthorize("session-b", DeviceFp, RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
    }

    [Fact]
    public void WrongDevice_IsRejected()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool ok = service.TryAuthorize(SessionId, "OTHER:DEVICE", RequestId, challenge,
            Sign(key, DeviceFp, RequestId, challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
    }

    [Fact]
    public void ConcurrentDuplicateAuthorization_SucceedsExactlyOnce()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();
        string proof = Sign(key, DeviceFp, RequestId, challenge, ts);

        int successes = 0;
        Parallel.For(0, 16, i =>
        {
            if (service.TryAuthorize(SessionId, DeviceFp, RequestId, challenge, proof, ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki))
            {
                System.Threading.Interlocked.Increment(ref successes);
            }
        });

        Assert.Equal(1, successes);
    }

    [Fact]
    public void ChallengeIssuedForOneRequest_CannotAuthorizeAnother()
    {
        var service = new UnlockAuthorizationService();
        var (key, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;
        long ts = NowMs();

        bool ok = service.TryAuthorize(SessionId, DeviceFp, "req-other", challenge,
            Sign(key, DeviceFp, "req-other", challenge, ts), ts, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, "req-other", challenge, ts), out _, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
    }

    [Fact]
    public async Task PacketRouter_UnlockWithoutProof_IsRejectedAndDoesNotEmitUnlockEvent()
    {
        var logger = new TestLogger();
        var capManager = new CapabilityManager(logger);
        var eventBus = new InMemoryEventBus(logger);
        var tokenStore = new TokenStore();
        var inputForwarder = new InputForwarder(logger);
        string tempDir = Path.Combine(Path.GetTempPath(), "Tether_UnlockTest_" + Guid.NewGuid().ToString("N"));
        var trustStore = new TrustStore(logger, tempDir);
        var deviceManager = new DeviceManager(logger, trustStore);
        var sessionManager = new SessionManager(deviceManager, logger);
        var identity = WindowsIdentity.CreateForTesting(logger);
        var pairingManager = new PairingManager(eventBus, logger, identity, deviceManager, throttleStatePath: "");

        int unlockEvents = 0;
        eventBus.Subscribe(evt =>
        {
            if (evt.EventType == TetherEventType.PHONE_UNLOCKED) Interlocked.Increment(ref unlockEvents);
        });

        var router = new PacketRouter(
            logger, capManager, eventBus, tokenStore, inputForwarder,
            adminManager: null!, sessionManager);

        using var session = new TetherSession(
            eventBus, logger, identity, deviceManager, sessionManager, pairingManager, router, inputForwarder);
        using var responseStream = new MemoryStream();
        session.SetStreamForTesting(responseStream);

        var (phoneKey, phoneSpki) = CreatePhoneKey();
        var (unlockKey, unlockSpki) = CreatePhoneKey();
        var device = new TetherDevice
        {
            DeviceId = "unlock-device",
            DisplayName = "TestPhone",
            Fingerprint = TrustStore.ComputeFingerprintOrNull(phoneSpki)!,
            PublicKeySpkiBase64 = phoneSpki,
            UnlockPublicKeySpkiBase64 = unlockSpki,
            Capabilities = new List<string> { "POWER_ELEVATED" },
            TrustState = DeviceTrustState.Paired
        };

        string reqId = Guid.NewGuid().ToString();
        string json = JsonSerializer.Serialize(new
        {
            type = "COMMAND_EXECUTE",
            requestId = reqId,
            command = "unlock",
            timestamp = NowMs(),
            unlockChallenge = "",
            unlockProof = ""
        });

        using var doc = JsonDocument.Parse(json);
        await router.RouteFrameAsync(doc, session, device, responseStream, CancellationToken.None);

        responseStream.Seek(0, SeekOrigin.Begin);
        byte[] lenBytes = new byte[4];
        Assert.Equal(4, await responseStream.ReadAsync(lenBytes, 0, 4));
        int frameLen = BinaryPrimitives.ReadInt32BigEndian(lenBytes);
        byte[] payload = new byte[frameLen];
        Assert.Equal(frameLen, await responseStream.ReadAsync(payload, 0, frameLen));

        using var respDoc = JsonDocument.Parse(payload);
        Assert.Equal("CONFIRM_COMMAND", respDoc.RootElement.GetProperty("type").GetString());
        Assert.False(respDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal(0, unlockEvents);

        phoneKey.Dispose();
        unlockKey.Dispose();
        identity.Dispose();
        try { Directory.Delete(tempDir, true); } catch { }
    }
    [Fact]
    public void OutOfRangeTimestamp_IsRejectedWithoutThrowing()
    {
        var service = new UnlockAuthorizationService();
        var (_, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;

        bool ok = service.TryAuthorize(
            SessionId, DeviceFp, RequestId, challenge, "AA==", long.MaxValue, spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, long.MaxValue), out string reason, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
        Assert.True(reason.Contains("timestamp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, service.PendingCount);
    }

    [Fact]
    public void OversizedProofEncoding_IsRejectedAndConsumesChallenge()
    {
        var service = new UnlockAuthorizationService();
        var (_, spki) = CreatePhoneKey();
        string challenge = service.IssueChallenge(SessionId, DeviceFp, RequestId)!;

        bool ok = service.TryAuthorize(
            SessionId, DeviceFp, RequestId, challenge, new string('A', 4096), NowMs(), spki, PqcPublicKeyBase64, SignPqc(DeviceFp, RequestId, challenge, NowMs()), out string reason, identityPublicKeySpkiBase64: IdentitySpki);

        Assert.False(ok);
        Assert.True(reason.Contains("protocol limits", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, service.PendingCount);
    }


    [Fact]
    public void ChallengeIssuance_IsBoundedPerDeviceWithoutBlockingOtherDevices()
    {
        var service = new UnlockAuthorizationService();
        for (int i = 0; i < UnlockAuthorizationService.MaxPendingChallengesPerDevice; i++)
            Assert.NotNull(service.IssueChallenge(SessionId, DeviceFp, $"device-req-{i}"));

        Assert.Null(service.IssueChallenge(SessionId, DeviceFp, "device-req-overflow"));
        Assert.NotNull(service.IssueChallenge(SessionId, "OTHER:DEVICE", "other-device-req"));
        Assert.Equal(UnlockAuthorizationService.MaxPendingChallengesPerDevice + 1, service.PendingCount);
    }

    [Fact]
    public void ConcurrentChallengeIssuance_NeverExceedsGlobalCapacity()
    {
        var service = new UnlockAuthorizationService();
        int issued = 0;

        Parallel.For(0, UnlockAuthorizationService.MaxPendingChallenges * 4, i =>
        {
            if (service.IssueChallenge(SessionId, $"DEVICE:{i}", $"req-{i}") != null)
                Interlocked.Increment(ref issued);
        });

        Assert.Equal(UnlockAuthorizationService.MaxPendingChallenges, issued);
        Assert.Equal(UnlockAuthorizationService.MaxPendingChallenges, service.PendingCount);
    }

}
