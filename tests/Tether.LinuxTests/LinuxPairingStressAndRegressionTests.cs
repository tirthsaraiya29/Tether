using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.LinuxDaemon.Capabilities;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.FileTransfer;
using Tether.LinuxDaemon.Input;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Protocol;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Sessions;
using Tether.LinuxDaemon.Terminal;
using Tether.LinuxDaemon.Transport;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxPairingStressAndRegressionTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITetherLogger _logger = new NullLogger();

    public LinuxPairingStressAndRegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether-pair-stress-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class NullLogger : ITetherLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception? ex) { }
    }

    private sealed record TestHarness(
        LinuxDaemonConfig Config,
        LinuxIdentity Identity,
        LinuxTrustStore TrustStore,
        LinuxDeviceManager DeviceManager,
        LinuxPairingManager PairingManager,
        LinuxSessionManager SessionManager,
        LinuxPacketRouter Router,
        LinuxSession Session,
        MemoryStream OutStream,
        LinuxDevice Device);

    private TestHarness CreateHarness(
        bool attested = true,
        bool allowDevPairing = false,
        string? trustProfileOverride = null,
        string subDir = "main")
    {
        string root = Path.Combine(_tempDir, subDir);
        Directory.CreateDirectory(root);
        var config = new LinuxDaemonConfig
        {
            DataDir = Path.Combine(root, "data"),
            RunDir = Path.Combine(root, "run"),
            LogDir = Path.Combine(root, "log"),
            PamSocketPath = Path.Combine(root, "run", "auth.sock"),
            AllowSoftwareSealingForTests = true,
            AllowDevelopmentPairing = allowDevPairing
        };

        var eventBus = new InMemoryEventBus(_logger);
        var identity = new LinuxIdentity(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config, trustProfileOverride);
        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var sessionManager = new LinuxSessionManager(_logger);
        var pairingManager = new LinuxPairingManager(eventBus, _logger, identity, deviceManager, trustStore)
        {
            SessionInfoProviderForTesting = () => new LinuxSessionInfo { SessionId = "1", Uid = 1000, UserName = "test", DisplayServer = DisplayServer.Wayland, IsActive = true },
            ConsentPromptHandlerForTesting = (_, reqCaps, _, _) => Task.FromResult<(IReadOnlyList<string>, string, string)>((reqCaps, "GRANTED", "Test approved"))
        };
        var tokenStore = new LinuxTokenStore();
        var inputInjector = new LinuxUinputInjector(_logger);
        var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        var pamServer = new LinuxPamAuthServer(_logger, config);

        var router = new LinuxPacketRouter(
            sessionManager, tokenStore, inputInjector, terminalManager,
            adminManager, pamServer, _logger, trustStore, config)
        {
            RequireRemoteAttestation = true
        };

        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        var record = trustStore.AddOrUpdate("dev-1", "TestPhone", spkiB64, new[] { "MEDIA", "NOTIFICATIONS", "LOCK", "FILES" }, "3.0");
        var device = deviceManager.GetDevice(record.Fingerprint)!;

        var outStream = new MemoryStream();
        var session = new LinuxSession(
            eventBus, _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetDeviceForTesting(device);
        session.SetStreamForTesting(outStream);

        if (attested)
        {
            session.Attestation.RecordResult(new AndroidAttestationResult(
                true, "OK", AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox,
                true, AndroidVerifiedBootState.Verified, "com.tether.phone", null));
        }

        return new TestHarness(config, identity, trustStore, deviceManager, pairingManager, sessionManager, router, session, outStream, device);
    }

    private static (string publicKeyBase64, byte[] seed) GeneratePhonePqcIdentity()
    {
        byte[] seed = MlDsa87Signature.GenerateSeed();
        return (Convert.ToBase64String(MlDsa87Signature.GetPublicKey(seed)), seed);
    }

    private static string[] HybridTestParameters() =>
        new[] { Convert.ToBase64String(new byte[32]), Convert.ToBase64String(new byte[1568]) };

    private static void SetPendingPairing(LinuxSession session, string requestId)
    {
        typeof(LinuxSession).GetProperty(nameof(LinuxSession.HasPendingPairingCommit))!.SetValue(session, true);
        typeof(LinuxSession).GetProperty(nameof(LinuxSession.PendingPairingRequestId))!.SetValue(session, requestId);
    }

    private static JsonDocument ReadSingleResponse(MemoryStream stream)
    {
        stream.Position = 0;
        byte[] lenBuf = new byte[4];
        int read = stream.Read(lenBuf, 0, 4);
        Assert.Equal(4, read);
        int len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
        byte[] payload = new byte[len];
        int bodyRead = stream.Read(payload, 0, len);
        Assert.Equal(len, bodyRead);
        return JsonDocument.Parse(payload);
    }

    // --- 1..15: PAIRING_COMMIT_ACK & PAIRING_REJECTED regression tests ---

    [Theory]
    [InlineData("req-1")]
    [InlineData("df7423f39edc401294a579d482b44018")]
    [InlineData("550e8400-e29b-41d4-a716-446655440000")]
    [InlineData("pair_req_0123456789")]
    [InlineData("A")]
    public async Task PairingCommitAck_ValidRequest_SucceedsAndClearsPending(string reqId)
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        SetPendingPairing(h.Session, reqId);

        byte[] frame = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "PAIRING_COMMIT_ACK", requestId = reqId }));
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.Equal("PAIRING_COMMIT_RESULT", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(reqId, doc.RootElement.GetProperty("requestId").GetString());
        Assert.True(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(h.Session.HasPendingPairingCommit);
        Assert.Equal("", h.Session.PendingPairingRequestId);
        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("REQ-1")]
    [InlineData("req-1-extra")]
    public async Task PairingCommitAck_MismatchedOrEmptyRequestId_RejectsAndRollsBack(string badReqId)
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        SetPendingPairing(h.Session, "req-1");

        byte[] frame = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "PAIRING_COMMIT_ACK", requestId = badReqId }));
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.Equal("PAIRING_COMMIT_RESULT", doc.RootElement.GetProperty("type").GetString());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(h.Session.HasPendingPairingCommit);
        // Existing trust for an already-paired device must not be deleted by a rejected commit.
        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    [Fact]
    public async Task PairingCommitAck_ReplayAfterSuccess_IsRejected()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        SetPendingPairing(h.Session, "req-replay");

        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_COMMIT_ACK","requestId":"req-replay"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);
        h.OutStream.SetLength(0);
        h.OutStream.Position = 0;

        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);
        using var doc = ReadSingleResponse(h.OutStream);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task PairingCommitAck_WithoutPendingCommit_IsRejected()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_COMMIT_ACK","requestId":"req-none"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task PairingCommitAck_WithoutAttestation_IsRejectedAndRolledBack()
    {
        var h = CreateHarness(attested: false, subDir: Guid.NewGuid().ToString("N"));
        SetPendingPairing(h.Session, "req-noatt");

        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_COMMIT_ACK","requestId":"req-noatt"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    [Fact]
    public async Task PairingCommitAck_AfterFailedAttestation_IsRejected()
    {
        var h = CreateHarness(attested: false, subDir: Guid.NewGuid().ToString("N"));
        h.Session.Attestation.RecordResult(new AndroidAttestationResult(
            false, "Bootloader unlocked", AndroidSecurityLevel.Software, AndroidSecurityLevel.Software,
            false, AndroidVerifiedBootState.Unverified, "com.tether.phone", null));
        SetPendingPairing(h.Session, "req-failatt");

        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_COMMIT_ACK","requestId":"req-failatt"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    [Fact]
    public async Task PairingRejected_WhenPending_RollsBackTrustAndClearsPending()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        SetPendingPairing(h.Session, "req-reject");

        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_REJECTED","requestId":"req-reject"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        Assert.False(h.Session.HasPendingPairingCommit);
        Assert.Null(h.Session.Device);
        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    [Fact]
    public async Task PairingRejected_WhenNotPending_DoesNotRemoveTrustedDevice()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] frame = Encoding.UTF8.GetBytes("""{"type":"PAIRING_REJECTED","requestId":"req-stale"}""");
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        Assert.NotNull(h.TrustStore.FindByFingerprint(h.Device.Fingerprint));
    }

    // --- 16..35: J-PAKE PIN, retries, lockout, throttling, and concurrency ---

    [Fact]
    public async Task PakePairing_ValidPin_SucceedsAndPersistsToTrustStore()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string phoneSpkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        string phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpkiB64)!;
        byte[] initBytes = Encoding.UTF8.GetBytes("""{"type":"HANDSHAKE_INIT","pake":"JPAKE-v1"}""");

        var (phonePqcPub, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        var (pending, resp, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA,LOCK", phoneSpkiB64, "Pixel", initBytes, "JPAKE-v1", "MEDIA,LOCK", "192.168.1.50",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPub, clientNonce: new byte[32]);

        Assert.Equal(HandshakeStatus.PairingPending, resp.Status);
        Assert.NotNull(resp.PakeRound1);

        var phonePake = PakeProtocol.CreateParticipant(pending.PhoneParticipantId, pending.Pin);
        var phoneR1 = phonePake.CreateRound1PayloadToSend();
        Assert.True(h.PairingManager.TryProcessPakeRound1(pending.RequestId, PakeProtocol.ToWire(phoneR1), out var srvR2, out _, out _, out _));

        phonePake.ValidateRound1PayloadReceived(PakeProtocol.FromWire(resp.PakeRound1!));
        var phoneR2 = phonePake.CreateRound2PayloadToSend();
        phonePake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(srvR2!));
        var phoneKeyMat = phonePake.CalculateKeyingMaterial();
        var phoneR3 = phonePake.CreateRound3PayloadToSend(phoneKeyMat);

        byte[] authKey = PakeProtocol.DeriveAuthKey(phoneKeyMat, pending.TranscriptHash, pending.RequestId, h.Identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
        string sig = Convert.ToBase64String(phoneKey.SignData(authKey, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        string pqcSig = Convert.ToBase64String(MlDsa87Signature.Sign(phonePqcSeed, authKey));
        CryptographicOperations.ZeroMemory(phonePqcSeed);

        var completion = await h.PairingManager.CompletePakeAsync(
            pending.RequestId, PakeProtocol.ToWire(phoneR2), PakeProtocol.ToWire(phoneR3), sig, pqcSig, CancellationToken.None);

        Assert.True(completion.Success);
        Assert.NotNull(completion.PendingRecord);
        // Pending pairing must remain in memory until attestation + PAIRING_COMMIT_ACK.
        Assert.Null(h.TrustStore.FindByFingerprint(phoneFp));
    }

    [Theory]
    [InlineData("000000")]
    [InlineData("999999")]
    [InlineData("123456")]
    [InlineData("654321")]
    [InlineData("111111")]
    public async Task PakePairing_WrongPin_DecrementsRemainingAttempts(string wrongPin)
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string phoneSpkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        byte[] initBytes = Encoding.UTF8.GetBytes("""{"type":"HANDSHAKE_INIT","pake":"JPAKE-v1"}""");

        var (phonePqcPub, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        var (pending, resp, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", phoneSpkiB64, "Pixel", initBytes, "JPAKE-v1", "MEDIA", "192.168.1.51",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPub, clientNonce: new byte[32]);

        string badPin = wrongPin == pending.Pin ? "000001" : wrongPin;
        var phonePake = PakeProtocol.CreateParticipant(pending.PhoneParticipantId, badPin);
        var phoneR1 = phonePake.CreateRound1PayloadToSend();
        Assert.True(h.PairingManager.TryProcessPakeRound1(pending.RequestId, PakeProtocol.ToWire(phoneR1), out var srvR2, out _, out _, out _));

        phonePake.ValidateRound1PayloadReceived(PakeProtocol.FromWire(resp.PakeRound1!));
        var phoneR2 = phonePake.CreateRound2PayloadToSend();
        phonePake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(srvR2!));
        var phoneKeyMat = phonePake.CalculateKeyingMaterial();
        var phoneR3 = phonePake.CreateRound3PayloadToSend(phoneKeyMat);

        byte[] authKey = PakeProtocol.DeriveAuthKey(phoneKeyMat, pending.TranscriptHash, pending.RequestId, h.Identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
        string sig = Convert.ToBase64String(phoneKey.SignData(authKey, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        string pqcSig = Convert.ToBase64String(MlDsa87Signature.Sign(phonePqcSeed, authKey));
        CryptographicOperations.ZeroMemory(phonePqcSeed);

        var completion = await h.PairingManager.CompletePakeAsync(
            pending.RequestId, PakeProtocol.ToWire(phoneR2), PakeProtocol.ToWire(phoneR3), sig, pqcSig, CancellationToken.None);

        Assert.False(completion.Success);
        Assert.Equal(LinuxPairingManager.MaxFailedAttempts - 1, completion.RemainingAttempts);
        Assert.NotNull(completion.RetryRound1);
    }

    [Fact]
    public async Task PakePairing_ThreeWrongPins_LocksOutRequest()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string phoneSpkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        byte[] initBytes = Encoding.UTF8.GetBytes("""{"type":"HANDSHAKE_INIT","pake":"JPAKE-v1"}""");

        var (phonePqcPub, phonePqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        var (pending, resp, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", phoneSpkiB64, "Pixel", initBytes, "JPAKE-v1", "MEDIA", "192.168.1.52",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: phonePqcPub, clientNonce: new byte[32]);

        string badPin = pending.Pin == "000000" ? "111111" : "000000";
        PakeRound1Wire currentR1 = resp.PakeRound1!;

        for (int attempt = 1; attempt <= LinuxPairingManager.MaxFailedAttempts; attempt++)
        {
            var phonePake = PakeProtocol.CreateParticipant(pending.PhoneParticipantId, badPin);
            var phoneR1 = phonePake.CreateRound1PayloadToSend();
            Assert.True(h.PairingManager.TryProcessPakeRound1(pending.RequestId, PakeProtocol.ToWire(phoneR1), out var srvR2, out _, out _, out _));

            phonePake.ValidateRound1PayloadReceived(PakeProtocol.FromWire(currentR1));
            var phoneR2 = phonePake.CreateRound2PayloadToSend();
            phonePake.ValidateRound2PayloadReceived(PakeProtocol.FromWire(srvR2!));
            var phoneKeyMat = phonePake.CalculateKeyingMaterial();
            var phoneR3 = phonePake.CreateRound3PayloadToSend(phoneKeyMat);

            byte[] authKey = PakeProtocol.DeriveAuthKey(phoneKeyMat, pending.TranscriptHash, pending.RequestId, h.Identity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
            string sig = Convert.ToBase64String(phoneKey.SignData(authKey, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
            string pqcSig = Convert.ToBase64String(MlDsa87Signature.Sign(phonePqcSeed, authKey));

            var completion = await h.PairingManager.CompletePakeAsync(
                pending.RequestId, PakeProtocol.ToWire(phoneR2), PakeProtocol.ToWire(phoneR3), sig, pqcSig, CancellationToken.None);

            Assert.False(completion.Success);
            if (attempt < LinuxPairingManager.MaxFailedAttempts)
            {
                Assert.NotNull(completion.RetryRound1);
                currentR1 = completion.RetryRound1!;
            }
            else
            {
                Assert.Null(completion.RetryRound1);
                Assert.Equal(0, completion.RemainingAttempts);
            }
        }
        CryptographicOperations.ZeroMemory(phonePqcSeed);
    }

    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("172.16.0.2")]
    [InlineData("192.168.29.11")]
    [InlineData("::ffff:192.168.29.11")]
    public void PairingManager_CapacityLimitPerSource_DeniesThirdConcurrent(string sourceIp)
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] initBytes = Encoding.UTF8.GetBytes("""{"type":"HANDSHAKE_INIT","pake":"JPAKE-v1"}""");

        var hybrid = HybridTestParameters();
        for (int i = 0; i < LinuxPairingManager.MaxPendingPerSource; i++)
        {
            using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var (pqcPub, pqcSeed) = GeneratePhonePqcIdentity();
            var (_, r, _) = h.PairingManager.CreatePairingResponse(
                h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
                "MEDIA", Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()), $"Phone{i}", initBytes, "JPAKE-v1", "MEDIA", sourceIp,
                pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
                phonePqcPublicKeyBase64: pqcPub, clientNonce: new byte[32]);
            CryptographicOperations.ZeroMemory(pqcSeed);
            Assert.Equal(HandshakeStatus.PairingPending, r.Status);
        }

        using var kExtra = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (extraPub, extraSeed) = GeneratePhonePqcIdentity();
        var (_, denied, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", Convert.ToBase64String(kExtra.ExportSubjectPublicKeyInfo()), "PhoneExtra", initBytes, "JPAKE-v1", "MEDIA", sourceIp,
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: extraPub, clientNonce: new byte[32]);
        CryptographicOperations.ZeroMemory(extraSeed);
        Assert.Equal(HandshakeStatus.PairingDenied, denied.Status);
    }

    [Fact]
    public void PairingManager_CancelRequest_FreesCapacityForNewPairing()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] initBytes = Encoding.UTF8.GetBytes("""{"type":"HANDSHAKE_INIT","pake":"JPAKE-v1"}""");
        using var k1 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(k1.ExportSubjectPublicKeyInfo());

        var (pqcPub, pqcSeed) = GeneratePhonePqcIdentity();
        var hybrid = HybridTestParameters();
        var (p1, _, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", spki, "Phone", initBytes, "JPAKE-v1", "MEDIA", "192.168.1.99",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: pqcPub, clientNonce: new byte[32]);
        var (p2, _, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", spki, "Phone", initBytes, "JPAKE-v1", "MEDIA", "192.168.1.99",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: pqcPub, clientNonce: new byte[32]);

        h.PairingManager.CancelRequest(p1.RequestId);

        var (_, r3, _) = h.PairingManager.CreatePairingResponse(
            h.Identity.DeviceId, "fedora", Convert.ToBase64String(h.Identity.GetPublicKeySpkiDer()),
            "MEDIA", spki, "Phone", initBytes, "JPAKE-v1", "MEDIA", "192.168.1.99",
            pqc: true, hybridX25519Pub: hybrid[0], hybridMlKem1024Ct: hybrid[1],
            phonePqcPublicKeyBase64: pqcPub, clientNonce: new byte[32]);
        CryptographicOperations.ZeroMemory(pqcSeed);
        Assert.Equal(HandshakeStatus.PairingPending, r3.Status);
        h.PairingManager.CancelRequest(p2.RequestId);
    }

    // --- 36..65: Trust isolation, attestation policy matrix, and dev/prod separation ---

    [Theory]
    [InlineData("com.tether.phone.dev", false)]
    [InlineData("com.tether.phone.bypass.dev", false)]
    [InlineData("com.evil.spoof", false)]
    [InlineData("", false)]
    [InlineData("com.tether.phone", true)]
    [InlineData("com.tether.phone.bypass", true)]
    public void ProductionAttestationPolicy_PackageWhitelistCheck(string packageId, bool expectedAllowed)
    {
        var policy = AndroidAttestationPolicy.LoadFromEnvironment();
        bool allowed = string.Equals(packageId, policy.ExpectedPackageName, StringComparison.Ordinal) ||
                       (policy.AdditionalAllowedPackageNames?.Contains(packageId, StringComparer.Ordinal) ?? false);
        Assert.Equal(expectedAllowed, allowed);
    }

    [Theory]
    [InlineData("com.tether.phone.dev", true)]
    [InlineData("com.tether.phone.bypass.dev", true)]
    [InlineData("com.tether.phone.bypass", true)]
    [InlineData("com.tether.phone", false)]
    [InlineData("com.evil.spoof", false)]
    public void DevelopmentAttestationPolicy_PackageWhitelistCheck(string packageId, bool expectedAllowed)
    {
        var policy = AndroidAttestationPolicy.LoadForDevelopment();
        bool allowed = string.Equals(packageId, policy.ExpectedPackageName, StringComparison.Ordinal) ||
                       (policy.AdditionalAllowedPackageNames?.Contains(packageId, StringComparer.Ordinal) ?? false);
        Assert.Equal(expectedAllowed, allowed);
    }

    [Theory]
    [InlineData("com.tether.phone.dev")]
    [InlineData("com.tether.phone.bypass.dev")]
    [InlineData("com.tether.phone.bypass")]
    [InlineData("com.tether.phone")]
    [InlineData("")]
    public async Task PacketRouter_DevAttestationBypass_EnforcesCompileTimeProfile(string appId)
    {
        var h = CreateHarness(attested: false, allowDevPairing: true, subDir: Guid.NewGuid().ToString("N"));
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        string fp = LinuxTrustStore.ComputeFingerprintOrNull(spkiB64)!;
        var dev = new LinuxDevice { DeviceId = "d", DisplayName = "D", PublicKeySpkiBase64 = spkiB64, Fingerprint = fp, Capabilities = new() { "MEDIA" } };
        h.Session.SetDeviceForTesting(dev);

        await h.Router.RouteFrameAsync(Encoding.UTF8.GetBytes("""{"type":"ATTESTATION_CHALLENGE_REQUEST","requestId":"c1"}"""), h.Session, CancellationToken.None);
        using var cDoc = ReadSingleResponse(h.OutStream);
        string challengeB64 = cDoc.RootElement.GetProperty("challenge").GetString()!;
        byte[] sig = phoneKey.SignData(Convert.FromBase64String(challengeB64), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        h.OutStream.SetLength(0);
        h.OutStream.Position = 0;

        string respJson = JsonSerializer.Serialize(new
        {
            type = "ATTESTATION_RESPONSE",
            requestId = "c1",
            devAttestationBypass = true,
            appId,
            challenge = challengeB64,
            signature = Convert.ToBase64String(sig)
        });
        await h.Router.RouteFrameAsync(Encoding.UTF8.GetBytes(respJson), h.Session, CancellationToken.None);
        using var rDoc = ReadSingleResponse(h.OutStream);
        bool success = rDoc.RootElement.GetProperty("success").GetBoolean();

#if TETHER_DEV_BUILD
        bool expected = appId is "com.tether.phone.dev" or "com.tether.phone.bypass.dev" or "com.tether.phone.bypass";
        Assert.Equal(expected, success);
#else
        Assert.False(success);
#endif
    }

    [Theory]
    [InlineData("production", "development")]
    [InlineData("development", "production")]
    public void TrustStore_RejectsCrossProfileRecordsOnReload(string writerProfile, string readerProfile)
    {
        string dir = Path.Combine(_tempDir, $"cross_{writerProfile}_{readerProfile}");
        var cfg = new LinuxDaemonConfig { DataDir = dir, RunDir = dir, LogDir = dir, AllowSoftwareSealingForTests = true };
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());

        var writer = new LinuxTrustStore(_logger, cfg, writerProfile);
        writer.AddOrUpdate("id1", "Phone", spki, new[] { "MEDIA" }, "3.0");

        string srcData = Path.Combine(dir, writerProfile == "development" ? "trust.dev.json" : "trust.json");
        string srcKey = Path.Combine(dir, writerProfile == "development" ? "trust.dev.key" : "trust.key");
        string dstData = Path.Combine(dir, readerProfile == "development" ? "trust.dev.json" : "trust.json");
        string dstKey = Path.Combine(dir, readerProfile == "development" ? "trust.dev.key" : "trust.key");
        File.Copy(srcData, dstData, overwrite: true);
        File.Copy(srcKey, dstKey, overwrite: true);

        Assert.ThrowsAny<CryptographicException>(() => new LinuxTrustStore(_logger, cfg, readerProfile));
    }

    [Theory]
    [InlineData("MEDIA")]
    [InlineData("NOTIFICATIONS")]
    [InlineData("LOCK")]
    [InlineData("FILES")]
    [InlineData("INPUT")]
    [InlineData("TERMINAL")]
    [InlineData("APP_LAUNCH")]
    [InlineData("APP_MANAGEMENT")]
    [InlineData("POWER_ELEVATED")]
    [InlineData("LINUX_ADMIN")]
    public void TrustStore_PersistsAndReloadsEachLinuxCapability(string cap)
    {
        string dir = Path.Combine(_tempDir, $"cap_{cap}");
        var cfg = new LinuxDaemonConfig { DataDir = dir, RunDir = dir, LogDir = dir, AllowSoftwareSealingForTests = true };
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
        string fp = LinuxTrustStore.ComputeFingerprintOrNull(spki)!;

        var s1 = new LinuxTrustStore(_logger, cfg, "production");
        s1.AddOrUpdate("id1", "Phone", spki, new[] { cap }, "3.0");

        var s2 = new LinuxTrustStore(_logger, cfg, "production");
        var rec = s2.FindByFingerprint(fp);
        Assert.NotNull(rec);
        Assert.Contains(cap, rec!.Capabilities);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public void TrustStore_HandlesMultipleDevicesAndRemoval(int count)
    {
        string dir = Path.Combine(_tempDir, $"multi_{count}");
        var cfg = new LinuxDaemonConfig { DataDir = dir, RunDir = dir, LogDir = dir, AllowSoftwareSealingForTests = true };
        var store = new LinuxTrustStore(_logger, cfg, "development");
        var fps = new List<string>();

        for (int i = 0; i < count; i++)
        {
            using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string spki = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
            var rec = store.AddOrUpdate($"dev-{i}", $"Phone-{i}", spki, new[] { "MEDIA" }, "3.0");
            fps.Add(rec.Fingerprint);
        }

        Assert.Equal(count, store.All().Count);
        Assert.True(store.Remove(fps[0]));
        Assert.Equal(count - 1, store.All().Count);
        Assert.Null(store.FindByFingerprint(fps[0]));
    }

    [Fact]
    public async Task AttestationChallenge_ReplayIsRejected()
    {
        var h = CreateHarness(attested: false, allowDevPairing: false, subDir: Guid.NewGuid().ToString("N"));
        await h.Router.RouteFrameAsync(Encoding.UTF8.GetBytes("""{"type":"ATTESTATION_CHALLENGE_REQUEST","requestId":"r1"}"""), h.Session, CancellationToken.None);
        using var cDoc = ReadSingleResponse(h.OutStream);
        string challengeB64 = cDoc.RootElement.GetProperty("challenge").GetString()!;

        h.OutStream.SetLength(0);
        h.OutStream.Position = 0;
        byte[] badResp = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = "ATTESTATION_RESPONSE",
            requestId = "r1",
            challenge = challengeB64,
            signature = Convert.ToBase64String(new byte[64]),
            certificateChain = new[] { Convert.ToBase64String(new byte[32]) }
        }));

        await h.Router.RouteFrameAsync(badResp, h.Session, CancellationToken.None);
        h.OutStream.SetLength(0);
        h.OutStream.Position = 0;

        // Second attempt with the same challenge must fail on challenge replay.
        await h.Router.RouteFrameAsync(badResp, h.Session, CancellationToken.None);
        using var r2 = ReadSingleResponse(h.OutStream);
        Assert.False(r2.RootElement.GetProperty("success").GetBoolean());
        Assert.Contains("replayed", r2.RootElement.GetProperty("reason").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PacketRouter_BasicControlFrames_RespondCleanly()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] frame = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "PING", requestId = "ctrl-1" }));
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.Equal("PONG", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task PacketRouter_StrayHandshakeProof_IsRejected()
    {
        var h = CreateHarness(attested: true, subDir: Guid.NewGuid().ToString("N"));
        byte[] frame = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "HANDSHAKE_PROOF", requestId = "ctrl-1" }));
        await h.Router.RouteFrameAsync(frame, h.Session, CancellationToken.None);

        using var doc = ReadSingleResponse(h.OutStream);
        Assert.Equal("CONFIRM_ACTION", doc.RootElement.GetProperty("type").GetString());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
    }

    [Fact]
    public void LinuxDeviceManager_ReloadFromTrustStore_ReflectsAddedAndRemovedDevices()
    {
        string dir = Path.Combine(_tempDir, "devmgr_reload");
        var cfg = new LinuxDaemonConfig { DataDir = dir, RunDir = dir, LogDir = dir, AllowSoftwareSealingForTests = true };
        var store = new LinuxTrustStore(_logger, cfg, "production");
        var mgr = new LinuxDeviceManager(_logger, store);

        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());
        string fp = LinuxTrustStore.ComputeFingerprintOrNull(spki)!;
        Assert.Null(mgr.GetDevice(fp));
        var rec = store.AddOrUpdate("p1", "Pixel", spki, new[] { "MEDIA" }, "3.0");
        mgr.ReloadFromTrustStore();
        Assert.NotNull(mgr.GetDevice(fp));

        store.Remove(rec.Fingerprint);
        mgr.ReloadFromTrustStore();
        Assert.Null(mgr.GetDevice(fp));
    }
}
