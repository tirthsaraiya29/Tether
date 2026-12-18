using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxConcurrencyAndLifecycleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SerilogTetherLogger _logger = new();

    public LinuxConcurrencyAndLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether-conc-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Broken pipe");
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromException(new IOException("Broken pipe"));
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException(new IOException("Broken pipe"));
    }

    private (LinuxIdentity Identity, LinuxTrustStore TrustStore, LinuxDeviceManager DeviceManager, LinuxSessionManager SessionManager, LinuxPairingManager PairingManager, LinuxPacketRouter Router) CreateHarness()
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
            RequireRemoteAttestation = false
        };
        return (identity, trustStore, deviceManager, sessionManager, pairingManager, router);
    }

    [Fact]
    public async Task LinuxSession_ConcurrentWritesAndDoubleDispose_AreIdempotentAndSafe()
    {
        var (identity, trustStore, deviceManager, sessionManager, pairingManager, router) = CreateHarness();
        using var _ = identity;

        using var outStream = new MemoryStream();
        var session = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetStreamForTesting(outStream);

        var writers = Enumerable.Range(0, 16)
            .Select(i => Task.Run(async () =>
            {
                for (int j = 0; j < 20; j++)
                {
                    await session.WriteJsonFrameSafeAsync(new { type = "PONG", idx = i * 20 + j }, CancellationToken.None);
                }
            }))
            .ToArray();

        await Task.Delay(5);
        session.Dispose();
        session.Dispose(); // Second dispose must be a no-op

        await Task.WhenAll(writers);
    }

    [Fact]
    public async Task BroadcastToAuthorizedAsync_IsolatesFailingSessionFromHealthySessions()
    {
        var (identity, trustStore, deviceManager, sessionManager, pairingManager, router) = CreateHarness();
        using var _ = identity;

        using var failingSession = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        failingSession.SetDeviceForTesting(new LinuxDevice { DeviceId = "bad", Fingerprint = "bad", Capabilities = new() { "MEDIA" } });
        failingSession.SetStreamForTesting(new ThrowingStream());

        using var healthyStream = new MemoryStream();
        using var healthySession = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        healthySession.SetDeviceForTesting(new LinuxDevice { DeviceId = "good", Fingerprint = "good", Capabilities = new() { "MEDIA" } });
        healthySession.SetStreamForTesting(healthyStream);

        sessionManager.RegisterSession(failingSession);
        sessionManager.RegisterSession(healthySession);

        await sessionManager.BroadcastToAuthorizedAsync(
            s => s.Device?.Capabilities.Contains("MEDIA") == true,
            new { type = "TEST_PING", ok = true },
            CancellationToken.None);

        healthyStream.Position = 0;
        var frame = await FrameCodec.ReadFrameAsync(healthyStream, CancellationToken.None);
        Assert.NotNull(frame);
        using var doc = JsonDocument.Parse(frame!);
        Assert.Equal("TEST_PING", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public async Task ConcurrentCapabilityRevocation_PreventsUnauthorizedCommandExecution()
    {
        var (identity, trustStore, deviceManager, sessionManager, pairingManager, router) = CreateHarness();
        using var _ = identity;

        var record = trustStore.AddOrUpdate("dev-race", "Phone", Convert.ToBase64String(identity.GetPublicKeySpkiDer()),
            new[] { "MEDIA", "LINUX_ADMIN" }, "3.0");
        using var outStream = new MemoryStream();
        using var session = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetDeviceForTesting(deviceManager.GetDevice(record.Fingerprint)!);
        session.SetStreamForTesting(outStream);
        sessionManager.RegisterSession(session);

        var revokeTask = Task.Run(() => router.ApplyCapabilityUpdateAsync(record.Fingerprint, new[] { "MEDIA" }));
        var requestTasks = Enumerable.Range(0, 10).Select(i =>
            router.RouteFrameAsync(
                Encoding.UTF8.GetBytes($"{{\"type\":\"ADMIN_TELEMETRY_GET\",\"requestId\":\"r{i}\"}}"),
                session));

        await Task.WhenAll(requestTasks.Append(revokeTask));

        // After revocation completes, every subsequent request must be rejected.
        using var postStream = new MemoryStream();
        session.SetStreamForTesting(postStream);
        await router.RouteFrameAsync(
            Encoding.UTF8.GetBytes("{\"type\":\"ADMIN_TELEMETRY_GET\",\"requestId\":\"post\"}"),
            session);

        postStream.Position = 0;
        var raw = await FrameCodec.ReadFrameAsync(postStream, CancellationToken.None);
        Assert.NotNull(raw);
        using var doc = JsonDocument.Parse(raw!);
        Assert.Equal("CONFIRM_ACTION", doc.RootElement.GetProperty("type").GetString());
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
    }
}
