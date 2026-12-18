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
using Tether.Shared.Security;
using Tether.CommunicationService.Sessions;
using Tether.CommunicationService.Transport;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Events;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_015_BiometricUnlockEnrollmentTests
{
    private const string SessionId = "session-enroll";
    private const string RequestId = "enroll-0001";

    private static (ECDsa key, string spki) CreateKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static string Sign(ECDsa key, string data) =>
        Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(data), HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));

    private static string SignUnlock(ECDsa key, string deviceFp, string requestId, string challenge, long ts) =>
        Sign(key, $"TETHER-UNLOCK-v3-MLDSA87:{deviceFp}:{requestId}:{challenge}:{ts}");

    private static readonly byte[] PqcSeed = MlDsa87Signature.GenerateSeed();
    private static readonly string PqcPublicKeyBase64 = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(PqcSeed));
    private static string SignPqc(string deviceFp, string requestId, string challenge, long ts)
    {
        byte[] transcript = Encoding.UTF8.GetBytes($"TETHER-UNLOCK-v3-MLDSA87:{deviceFp}:{requestId}:{challenge}:{ts}");
        try { return Convert.ToBase64String(MlDsa87Signature.Sign(PqcSeed, transcript)); }
        finally { CryptographicOperations.ZeroMemory(transcript); }
    }

    private static string SignPqcEnroll(string deviceFp, string requestId, string unlockSpki, long ts)
    {
        byte[] transcript = Encoding.UTF8.GetBytes(
            $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{deviceFp}:{requestId}:{unlockSpki}:{ts}");
        try { return Convert.ToBase64String(MlDsa87Signature.Sign(PqcSeed, transcript)); }
        finally { CryptographicOperations.ZeroMemory(transcript); }
    }

    private static byte[] TestWrap(byte[] plaintext)
    {
        byte[] envelope = new byte[4 + plaintext.Length];
        "TEST"u8.CopyTo(envelope);
        plaintext.CopyTo(envelope, 4);
        return envelope;
    }

    private static byte[] TestUnwrap(byte[] envelope) => envelope.AsSpan(4).ToArray();
    private static bool IsTestWrapped(byte[] envelope) =>
        envelope.Length >= 4 && envelope.AsSpan(0, 4).SequenceEqual("TEST"u8);

    [Fact]
    public void Authorization_RequiresAValidEnrolledKeyDistinctFromIdentity()
    {
        var service = new UnlockAuthorizationService();
        var (identity, identitySpki) = CreateKey();
        var (unlock, unlockSpki) = CreateKey();

        string challenge = service.IssueChallenge(SessionId, "AA:BB:CC", RequestId)!;
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Assert.True(service.TryAuthorize(SessionId, "AA:BB:CC", RequestId, challenge,
            SignUnlock(unlock, "AA:BB:CC", RequestId, challenge, ts), ts, unlockSpki, PqcPublicKeyBase64, SignPqc("AA:BB:CC", RequestId, challenge, ts), out string reason,
            identityPublicKeySpkiBase64: identitySpki), reason);

        identity.Dispose();
        unlock.Dispose();
    }

    [Fact]
    public void Authorization_RejectsIdentityKeyUsedAsUnlockKey()
    {
        var service = new UnlockAuthorizationService();
        var (identity, identitySpki) = CreateKey();

        string challenge = service.IssueChallenge(SessionId, "AA:BB:CC", RequestId)!;
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        bool ok = service.TryAuthorize(SessionId, "AA:BB:CC", RequestId, challenge,
            SignUnlock(identity, "AA:BB:CC", RequestId, challenge, ts), ts, identitySpki,
            PqcPublicKeyBase64, SignPqc("AA:BB:CC", RequestId, challenge, ts), out string reason, identityPublicKeySpkiBase64: identitySpki);

        Assert.False(ok);
        Assert.Contains("identity key", reason, StringComparison.OrdinalIgnoreCase);
        identity.Dispose();
    }

    [Fact]
    public void Authorization_RejectsMissingOrMalformedUnlockKey()
    {
        var service = new UnlockAuthorizationService();
        var (unlock, _) = CreateKey();
        var (identity, identitySpki) = CreateKey();

        string challenge = service.IssueChallenge(SessionId, "AA:BB:CC", RequestId)!;
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string proof = SignUnlock(unlock, "AA:BB:CC", RequestId, challenge, ts);

        Assert.False(service.TryAuthorize(SessionId, "AA:BB:CC", RequestId, challenge, proof, ts, "",
            PqcPublicKeyBase64, SignPqc("AA:BB:CC", RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: identitySpki));
        Assert.False(service.TryAuthorize(SessionId, "AA:BB:CC", RequestId, challenge, proof, ts, "bm90LWEta2V5",
            PqcPublicKeyBase64, SignPqc("AA:BB:CC", RequestId, challenge, ts), out _, identityPublicKeySpkiBase64: identitySpki));

        identity.Dispose();
        unlock.Dispose();
    }

    [Fact]
    public void TrustStore_PersistsEnrolledUnlockKeyAndSurvivesRestart()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tether_unlock_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var logger = new TestLogger();
        var (identity, identitySpki) = CreateKey();
        var (_, unlockSpki) = CreateKey();
        try
        {
            var trust = new TrustStore(logger, dir, TestWrap, TestUnwrap, IsTestWrapped);
            string fp = TrustStore.ComputeFingerprintOrNull(identitySpki)!;
            trust.AddOrUpdate(fp, "Phone", identitySpki, new[] { "POWER_ELEVATED" }, "2.0");

            Assert.True(trust.SetUnlockPublicKey(fp, unlockSpki));
            Assert.Equal(unlockSpki, trust.All().Single().UnlockPublicKeySpkiBase64);

            // A same-identity re-pair/update must not silently discard the independent
            // biometric key or force a second enrollment on the next unlock.
            trust.AddOrUpdate(fp, "Phone renamed", identitySpki, new[] { "MEDIA" }, "2.0");
            Assert.Equal(unlockSpki, trust.All().Single().UnlockPublicKeySpkiBase64);

            var reloaded = new TrustStore(logger, dir, TestWrap, TestUnwrap, IsTestWrapped);
            Assert.Equal(unlockSpki, reloaded.All().Single().UnlockPublicKeySpkiBase64);

            var devices = new DeviceManager(logger, reloaded);
            Assert.Equal(unlockSpki, devices.GetByFingerprint(fp)!.UnlockPublicKeySpkiBase64);
        }
        finally
        {
            identity.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Enrollment_RequiresIdentitySignatureOverTheExactKey()
    {
        var fixture = await RouterFixture.CreateAsync();
        try
        {
            var (attacker, _) = CreateKey();
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string unlockSpki = fixture.UnlockSpki;
            string transcript = $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{fixture.Fingerprint}:{RequestId}:{unlockSpki}:{ts}";

            var response = await fixture.RouteAsync(new
            {
                type = "UNLOCK_KEY_ENROLL_REQUEST",
                requestId = RequestId,
                unlockPublicKey = unlockSpki,
                timestamp = ts,
                signature = Sign(attacker, transcript),
                pqcSignature = SignPqcEnroll(fixture.Fingerprint, RequestId, unlockSpki, ts)
            });

            Assert.False(response.GetProperty("success").GetBoolean());
            Assert.Empty(fixture.Device.UnlockPublicKeySpkiBase64);
            attacker.Dispose();
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public async Task Enrollment_RejectsIdentityKeyAsUnlockKey()
    {
        var fixture = await RouterFixture.CreateAsync();
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string transcript = $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{fixture.Fingerprint}:{RequestId}:{fixture.IdentitySpki}:{ts}";

            var response = await fixture.RouteAsync(new
            {
                type = "UNLOCK_KEY_ENROLL_REQUEST",
                requestId = RequestId,
                unlockPublicKey = fixture.IdentitySpki,
                timestamp = ts,
                signature = Sign(fixture.IdentityKey, transcript),
                pqcSignature = SignPqcEnroll(fixture.Fingerprint, RequestId, fixture.IdentitySpki, ts)
            });

            Assert.False(response.GetProperty("success").GetBoolean());
            Assert.Empty(fixture.Device.UnlockPublicKeySpkiBase64);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public async Task Enrollment_AcceptsAValidIdentitySignedUnlockKey()
    {
        var fixture = await RouterFixture.CreateAsync();
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string transcript = $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{fixture.Fingerprint}:{RequestId}:{fixture.UnlockSpki}:{ts}";

            var response = await fixture.RouteAsync(new
            {
                type = "UNLOCK_KEY_ENROLL_REQUEST",
                requestId = RequestId,
                unlockPublicKey = fixture.UnlockSpki,
                timestamp = ts,
                signature = Sign(fixture.IdentityKey, transcript),
                pqcSignature = SignPqcEnroll(fixture.Fingerprint, RequestId, fixture.UnlockSpki, ts)
            });

            Assert.True(response.GetProperty("success").GetBoolean(),
                response.GetProperty("reason").GetString());
            Assert.Equal(fixture.UnlockSpki, fixture.Device.UnlockPublicKeySpkiBase64);
            Assert.Equal(fixture.UnlockSpki, fixture.Trust.All().Single().UnlockPublicKeySpkiBase64);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public async Task Enrollment_DeniesWhenDeviceLacksPowerElevatedCapability()
    {
        var fixture = await RouterFixture.CreateAsync(new[] { "MEDIA" });
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string transcript = $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{fixture.Fingerprint}:{RequestId}:{fixture.UnlockSpki}:{ts}";

            var response = await fixture.RouteAsync(new
            {
                type = "UNLOCK_KEY_ENROLL_REQUEST",
                requestId = RequestId,
                unlockPublicKey = fixture.UnlockSpki,
                timestamp = ts,
                signature = Sign(fixture.IdentityKey, transcript),
                pqcSignature = SignPqcEnroll(fixture.Fingerprint, RequestId, fixture.UnlockSpki, ts)
            });

            Assert.False(response.GetProperty("success").GetBoolean());
            Assert.Contains("POWER_ELEVATED", response.GetProperty("reason").GetString(),
                StringComparison.OrdinalIgnoreCase);
            Assert.Empty(fixture.Device.UnlockPublicKeySpkiBase64);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public async Task Enrollment_DeniesWhenPqcSignatureIsMissing()
    {
        var fixture = await RouterFixture.CreateAsync();
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string transcript = $"TETHER-UNLOCK-ENROLL-v3-MLDSA87:{fixture.Fingerprint}:{RequestId}:{fixture.UnlockSpki}:{ts}";

            var response = await fixture.RouteAsync(new
            {
                type = "UNLOCK_KEY_ENROLL_REQUEST",
                requestId = RequestId,
                unlockPublicKey = fixture.UnlockSpki,
                timestamp = ts,
                signature = Sign(fixture.IdentityKey, transcript)
            });

            Assert.False(response.GetProperty("success").GetBoolean());
            Assert.Contains("ML-DSA-87", response.GetProperty("reason").GetString(),
                StringComparison.OrdinalIgnoreCase);
            Assert.Empty(fixture.Device.UnlockPublicKeySpkiBase64);
        }
        finally { fixture.Dispose(); }
    }

    [Fact]
    public async Task Unlock_WithoutEnrolledKey_IsDeniedAndDoesNotEmitUnlockEvent()
    {
        var fixture = await RouterFixture.CreateAsync();
        try
        {
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var response = await fixture.RouteAsync(new
            {
                type = "COMMAND_EXECUTE",
                requestId = RequestId,
                command = "unlock",
                timestamp = ts,
                unlockChallenge = "",
                unlockProof = ""
            });

            Assert.False(response.GetProperty("success").GetBoolean());
            Assert.Contains("enrolled", response.GetProperty("reason").GetString(),
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, fixture.UnlockEvents);
        }
        finally { fixture.Dispose(); }
    }

    private sealed class RouterFixture : IDisposable
    {
        public ECDsa IdentityKey { get; private init; } = null!;
        public string IdentitySpki { get; private init; } = "";
        public string UnlockSpki { get; private init; } = "";
        public string Fingerprint { get; private init; } = "";
        public TrustStore Trust { get; private init; } = null!;
        public DeviceManager DeviceManager { get; private init; } = null!;
        public TetherDevice Device { get; private init; } = null!;
        public TetherSession Session { get; set; } = null!;
        public PacketRouter Router { get; set; } = null!;
        public MemoryStream ResponseStream { get; set; } = null!;
        public InMemoryEventBus EventBus { get; private init; } = null!;
        public int UnlockEvents;
        private string _dir = "";
        private WindowsIdentity _windowsIdentity = null!;
        private ECDsa _unlockKey = null!;

        public static async Task<RouterFixture> CreateAsync(string[]? capabilities = null)
        {
            var logger = new TestLogger();
            string dir = Path.Combine(Path.GetTempPath(), "tether_enroll_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            var (identityKey, identitySpki) = CreateKey();
            var (unlockKey, unlockSpki) = CreateKey();
            string fingerprint = TrustStore.ComputeFingerprintOrNull(identitySpki)!;
            string[] grantedCapabilities = capabilities is { Length: > 0 }
                ? capabilities
                : new[] { "POWER_ELEVATED" };

            var trust = new TrustStore(logger, dir);
            trust.AddOrUpdate(fingerprint, "TestPhone", identitySpki, grantedCapabilities, "2.0",
                PqcPublicKeyBase64);
            var deviceManager = new DeviceManager(logger, trust);
            var phone = deviceManager.GetByFingerprint(fingerprint)!;

            var eventBus = new InMemoryEventBus(logger);
            var fixture = new RouterFixture
            {
                IdentityKey = identityKey,
                IdentitySpki = identitySpki,
                UnlockSpki = unlockSpki,
                Fingerprint = fingerprint,
                Trust = trust,
                DeviceManager = deviceManager,
                Device = phone,
                EventBus = eventBus
            };
            fixture._dir = dir;
            fixture._unlockKey = unlockKey;
            eventBus.Subscribe(evt =>
            {
                if (evt.EventType == TetherEventType.PHONE_UNLOCKED)
                {
                    Interlocked.Increment(ref fixture.UnlockEvents);
                }
            });

            var capManager = new CapabilityManager(logger);
            var tokenStore = new TokenStore(dir);
            var inputForwarder = new InputForwarder(logger);
            var sessionManager = new SessionManager(deviceManager, logger);
            var windowsIdentity = WindowsIdentity.CreateForTesting(logger);
            var pairingManager = new PairingManager(eventBus, logger, windowsIdentity, deviceManager, throttleStatePath: "");
            var router = new PacketRouter(logger, capManager, eventBus, tokenStore, inputForwarder,
                adminManager: null!, sessionManager, deviceManager: deviceManager);
            // This fixture tests biometric enrollment and unlock authorization, not the
            // remote Android hardware-attestation exchange. Attestation verification is
            // covered separately by TETH_SEC_019.
            router.RequireRemoteAttestation = false;

            var session = new TetherSession(eventBus, logger, windowsIdentity, deviceManager,
                sessionManager, pairingManager, router, inputForwarder);
            var responseStream = new MemoryStream();
            session.SetStreamForTesting(responseStream);

            fixture._windowsIdentity = windowsIdentity;
            fixture.Router = router;
            fixture.Session = session;
            fixture.ResponseStream = responseStream;
            await Task.CompletedTask;
            return fixture;
        }

        public async Task<JsonElement> RouteAsync(object frame)
        {
            ResponseStream.SetLength(0);
            ResponseStream.Position = 0;

            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(frame));
            await Router.RouteFrameAsync(doc, Session, Device, ResponseStream, CancellationToken.None);

            ResponseStream.Position = 0;
            byte[] lenBytes = new byte[4];
            Assert.Equal(4, ResponseStream.Read(lenBytes, 0, 4));
            int frameLen = BinaryPrimitives.ReadInt32BigEndian(lenBytes);
            byte[] payload = new byte[frameLen];
            Assert.Equal(frameLen, ResponseStream.Read(payload, 0, frameLen));

            using var responseDoc = JsonDocument.Parse(payload);
            return responseDoc.RootElement.Clone();
        }

        public void Dispose()
        {
            IdentityKey.Dispose();
            _unlockKey.Dispose();
            _windowsIdentity.Dispose();
            try { Directory.Delete(_dir, true); } catch { }
        }
    }
}
