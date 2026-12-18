using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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

public sealed class LinuxCapabilityContractTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SerilogTetherLogger _logger = new();

    public LinuxCapabilityContractTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether-cap-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void CanonicalModel_RejectsWildcards_Unknowns_AndWindowsAdminOnLinux()
    {
        var parsed = TetherCapabilities.ParseLinuxCapabilities(
            "media,NOTIFICATIONS,lock,*,WINDOWS_ADMIN,ADMIN,DESKTOP,UNKNOWN_CAP,files",
            out var rejected);

        Assert.Equal(new[] { "MEDIA", "NOTIFICATIONS", "LOCK", "FILES" }, parsed);
        Assert.Equal(new[] { "*", "WINDOWS_ADMIN", "ADMIN", "DESKTOP", "UNKNOWN_CAP" }, rejected);
        Assert.False(TetherCapabilities.HasExactCapability(parsed, "WINDOWS_ADMIN"));
        Assert.False(TetherCapabilities.HasExactCapability(parsed, "*"));
        Assert.True(TetherCapabilities.HasExactCapability(new[] { "*" }, "MEDIA") == false);
    }

    [Fact]
    public void ResolveLinuxGranted_NeverGrantsUnrequestedOrWindowsAdmin()
    {
        var requested = TetherCapabilities.ParseLinuxRequestedSensitive("FILES,WINDOWS_ADMIN,ADMIN,INPUT");
        Assert.Equal(new[] { "FILES", "INPUT" }, requested);

        var granted = TetherCapabilities.ResolveLinuxGranted(requested, new[] { "FILES", "LINUX_ADMIN", "WINDOWS_ADMIN" });
        Assert.Equal(new[] { "MEDIA", "NOTIFICATIONS", "LOCK", "FILES" }, granted);
    }

    [Fact]
    public async Task PacketRouter_SeparatesAppLaunchFromAppManagement_AndRejectsWindowsAdmin()
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = _tempDir,
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            PamSocketPath = Path.Combine(_tempDir, "run", "auth.sock"),
            AllowSoftwareSealingForTests = true
        };
        using var identity = new LinuxIdentity(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config);
        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var sessionManager = new LinuxSessionManager(_logger);
        var pairingManager = new LinuxPairingManager(new InMemoryEventBus(_logger), _logger, identity, deviceManager, trustStore);
        var tokenStore = new LinuxTokenStore();
        using var inputInjector = new LinuxUinputInjector(_logger);
        using var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        using var pamServer = new LinuxPamAuthServer(_logger, config);

        var router = new LinuxPacketRouter(
            sessionManager, tokenStore, inputInjector, terminalManager, adminManager, pamServer, _logger, trustStore)
        {
            RequireRemoteAttestation = false
        };

        using var outStream = new MemoryStream();
        var device = new LinuxDevice
        {
            DeviceId = "dev-1",
            Fingerprint = "fp-1",
            Capabilities = new List<string> { "APP_MANAGEMENT", "WINDOWS_ADMIN" }
        };
        using var session = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetDeviceForTesting(device);
        session.SetStreamForTesting(outStream);

        // WINDOWS_ADMIN must be stripped on LinuxDevice assignment and rejected by ADMIN_TELEMETRY_GET
        Assert.DoesNotContain("WINDOWS_ADMIN", device.Capabilities);

        await router.RouteFrameAsync(Encoding.UTF8.GetBytes("{\"type\":\"ADMIN_TELEMETRY_GET\",\"requestId\":\"r1\"}"), session);
        await router.RouteFrameAsync(Encoding.UTF8.GetBytes("{\"type\":\"APP_LAUNCH\",\"requestId\":\"r2\",\"path\":\"nonexistent\"}"), session);
        await router.RouteFrameAsync(Encoding.UTF8.GetBytes("{\"type\":\"APP_GET_WINDOWS\",\"requestId\":\"r3\"}"), session);

        outStream.Position = 0;
        var frames = new List<JsonElement>();
        while (outStream.Position < outStream.Length)
        {
            var raw = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            if (raw == null) break;
            using var doc = JsonDocument.Parse(raw);
            frames.Add(doc.RootElement.Clone());
        }

        Assert.Equal(3, frames.Count);
        Assert.Equal("CONFIRM_ACTION", frames[0].GetProperty("type").GetString());
        Assert.False(frames[0].GetProperty("success").GetBoolean());
        Assert.Contains("LINUX_ADMIN", frames[0].GetProperty("reason").GetString());

        Assert.Equal("CONFIRM_ACTION", frames[1].GetProperty("type").GetString());
        Assert.False(frames[1].GetProperty("success").GetBoolean());
        Assert.Contains("APP_LAUNCH", frames[1].GetProperty("reason").GetString());

        Assert.Equal("WINDOWS_LIST_RESPONSE", frames[2].GetProperty("type").GetString());
    }

    [Fact]
    public async Task ApplyCapabilityUpdateAsync_RevokesLiveSessionCapabilitiesAndTokensImmediately()
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = _tempDir,
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            PamSocketPath = Path.Combine(_tempDir, "run", "auth.sock"),
            AllowSoftwareSealingForTests = true
        };
        using var identity = new LinuxIdentity(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config);
        var record = trustStore.AddOrUpdate("dev-2", "Phone", Convert.ToBase64String(identity.GetPublicKeySpkiDer()),
            new[] { "MEDIA", "NOTIFICATIONS", "LOCK", "FILES", "LINUX_ADMIN" }, "3.0");

        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var sessionManager = new LinuxSessionManager(_logger);
        var pairingManager = new LinuxPairingManager(new InMemoryEventBus(_logger), _logger, identity, deviceManager, trustStore);
        var tokenStore = new LinuxTokenStore();
        using var inputInjector = new LinuxUinputInjector(_logger);
        using var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        using var pamServer = new LinuxPamAuthServer(_logger, config);

        var router = new LinuxPacketRouter(
            sessionManager, tokenStore, inputInjector, terminalManager, adminManager, pamServer, _logger, trustStore)
        {
            RequireRemoteAttestation = false
        };

        using var outStream = new MemoryStream();
        var liveDevice = deviceManager.GetDevice(record.Fingerprint)!;
        using var session = new LinuxSession(
            new InMemoryEventBus(_logger), _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            router.RouteFrameAsync);
        session.SetDeviceForTesting(liveDevice);
        session.SetStreamForTesting(outStream);
        sessionManager.RegisterSession(session);

        string token = tokenStore.GenerateToken(TimeSpan.FromMinutes(10), record.Fingerprint, liveDevice.Capabilities);
        Assert.True(tokenStore.TryGetToken(token, out _));

        // Revoke FILES and LINUX_ADMIN mid-session
        await router.ApplyCapabilityUpdateAsync(record.Fingerprint, new[] { "MEDIA", "LOCK" });

        // Token must be revoked immediately
        Assert.False(tokenStore.TryGetToken(token, out _));

        // Subsequent ADMIN_TELEMETRY_GET on the live session must be rejected immediately
        await router.RouteFrameAsync(Encoding.UTF8.GetBytes("{\"type\":\"ADMIN_TELEMETRY_GET\",\"requestId\":\"r4\"}"), session);

        outStream.Position = 0;
        var frames = new List<JsonElement>();
        while (outStream.Position < outStream.Length)
        {
            var raw = await FrameCodec.ReadFrameAsync(outStream, CancellationToken.None);
            if (raw == null) break;
            using var doc = JsonDocument.Parse(raw);
            frames.Add(doc.RootElement.Clone());
        }

        Assert.Equal(2, frames.Count);
        Assert.Equal("CAPABILITIES_UPDATED", frames[0].GetProperty("type").GetString());
        Assert.Equal("MEDIA,LOCK", frames[0].GetProperty("capabilities").GetString());

        Assert.Equal("CONFIRM_ACTION", frames[1].GetProperty("type").GetString());
        Assert.False(frames[1].GetProperty("success").GetBoolean());
        Assert.Contains("LINUX_ADMIN", frames[1].GetProperty("reason").GetString());
    }
}
