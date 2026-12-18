using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.LinuxDaemon.Capabilities;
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

public sealed class LinuxPairingCommitAndAttestationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SerilogTetherLogger _logger = new();

    public LinuxPairingCommitAndAttestationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether-commit-att-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private (LinuxPacketRouter Router, LinuxSession Session, MemoryStream OutStream, LinuxTrustStore TrustStore) CreateRouterAndSession(bool attested)
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = _tempDir,
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            PamSocketPath = Path.Combine(_tempDir, "run", "auth.sock"),
            AllowSoftwareSealingForTests = true
        };
        var identity = new LinuxIdentity(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config);
        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var sessionManager = new LinuxSessionManager(_logger);
        var pairingManager = new LinuxPairingManager(new InMemoryEventBus(_logger), _logger, identity, deviceManager, trustStore);
        var tokenStore = new LinuxTokenStore();
        var inputInjector = new LinuxUinputInjector(_logger);
        var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        var pamServer = new LinuxPamAuthServer(_logger, config);

        var router = new LinuxPacketRouter(
            sessionManager, tokenStore, inputInjector, terminalManager, adminManager, pamServer, _logger, trustStore)
        {
            RequireRemoteAttestation = true
        };

        var record = trustStore.AddOrUpdate("dev-1", "Phone", Convert.ToBase64String(identity.GetPublicKeySpkiDer()),
            new[] { "MEDIA", "NOTIFICATIONS", "LOCK", "FILES" }, "3.0");

        var outStream = new MemoryStream();
        var session = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetDeviceForTesting(deviceManager.GetDevice(record.Fingerprint)!);
        session.SetStreamForTesting(outStream);

        if (attested)
        {
            session.Attestation.RecordResult(new AndroidAttestationResult(
                true, "OK", AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox,
                true, AndroidVerifiedBootState.Verified, "com.tether.phone", null));
        }

        return (router, session, outStream, trustStore);
    }

    [Fact]
    public async Task PairingCommitAck_WithoutValidAttestation_FailsClosedAndRevokesPending()
    {
        var (router, session, outStream, _) = CreateRouterAndSession(attested: false);
        using (session)
        using (outStream)
        {
            // Even if HasPendingPairingCommit were true, missing attestation must fail closed.
            await router.RouteFrameAsync(
                Encoding.UTF8.GetBytes("{\"type\":\"PAIRING_COMMIT_ACK\",\"requestId\":\"req-1\"}"),
                session);

            outStream.Position = 0;
            var raw = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            Assert.NotNull(raw);
            using var doc = JsonDocument.Parse(raw!);
            Assert.Equal("PAIRING_COMMIT_RESULT", doc.RootElement.GetProperty("type").GetString());
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
            Assert.False(session.HasPendingPairingCommit);
        }
    }

    [Fact]
    public async Task AttestationChallenge_RejectsMalformedOrReplayedResponses()
    {
        var (router, session, outStream, _) = CreateRouterAndSession(attested: false);
        using (session)
        using (outStream)
        {
            await router.RouteFrameAsync(
                Encoding.UTF8.GetBytes("{\"type\":\"ATTESTATION_CHALLENGE_REQUEST\",\"requestId\":\"att-1\"}"),
                session);

            await router.RouteFrameAsync(
                Encoding.UTF8.GetBytes("{\"type\":\"ATTESTATION_RESPONSE\",\"requestId\":\"att-1\",\"challenge\":\"AAAA\",\"signature\":\"AAAA\",\"certificateChain\":[]}"),
                session);

            outStream.Position = 0;
            var challengeFrame = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            var resultFrame = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            Assert.NotNull(challengeFrame);
            Assert.NotNull(resultFrame);

            using var chalDoc = JsonDocument.Parse(challengeFrame!);
            Assert.Equal("ATTESTATION_CHALLENGE", chalDoc.RootElement.GetProperty("type").GetString());
            Assert.True(chalDoc.RootElement.GetProperty("success").GetBoolean());

            using var resDoc = JsonDocument.Parse(resultFrame!);
            Assert.Equal("ATTESTATION_RESULT", resDoc.RootElement.GetProperty("type").GetString());
            Assert.False(resDoc.RootElement.GetProperty("success").GetBoolean());
            Assert.True(session.Attestation.HasFailed);
            Assert.False(session.Attestation.IsCurrentlyValid());
        }
    }

    [Fact]
    public async Task ExpiredAttestation_BlocksSensitiveOperations()
    {
        var (router, session, outStream, _) = CreateRouterAndSession(attested: false);
        using (session)
        using (outStream)
        {
            // Record an already-expired attestation
            session.Attestation.RecordResult(
                new AndroidAttestationResult(
                    true, "OK", AndroidSecurityLevel.StrongBox, AndroidSecurityLevel.StrongBox,
                    true, AndroidVerifiedBootState.Verified, "com.tether.phone", null),
                lifetime: TimeSpan.FromSeconds(1),
                nowUtc: DateTimeOffset.UtcNow.AddMinutes(-5));

            Assert.False(session.Attestation.IsCurrentlyValid());

            await router.RouteFrameAsync(
                Encoding.UTF8.GetBytes("{\"type\":\"FILE_TRANSFER_TOKEN_REQUEST\",\"requestId\":\"ft-1\"}"),
                session);

            outStream.Position = 0;
            var raw = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            Assert.NotNull(raw);
            using var doc = JsonDocument.Parse(raw!);
            Assert.Equal("FILE_TRANSFER_TOKEN_RESPONSE", doc.RootElement.GetProperty("type").GetString());
            Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        }
    }
}
