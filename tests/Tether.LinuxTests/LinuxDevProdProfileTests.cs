using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class LinuxDevProdProfileTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ITetherLogger _logger = new NullTetherLogger();

    public LinuxDevProdProfileTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether_profile_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ProductionBuild_NeverEnablesDevelopmentPairing_EvenWhenConfigSetsTrue()
    {
        string confPath = Path.Combine(_tempDir, "tether.conf");
        File.WriteAllText(confPath, """
        {
          "allowPairing": true,
          "allowDevelopmentPairing": true
        }
        """);

        var config = LinuxDaemonConfig.Load(confPath);

#if TETHER_DEV_BUILD
        Assert.True(BuildProfile.IsDevelopmentBuild);
        Assert.Equal("development", BuildProfile.Name);
        Assert.True(config.IsDevelopmentPairingEnabled);
#else
        Assert.False(BuildProfile.IsDevelopmentBuild);
        Assert.Equal("production", BuildProfile.Name);
        Assert.False(config.IsDevelopmentPairingEnabled);
#endif
    }

    [Fact]
    public void TrustStore_IsolatesDevelopmentAndProductionRecords()
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = Path.Combine(_tempDir, "data"),
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            AllowSoftwareSealingForTests = true
        };

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spkiB64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

        var devStore = new LinuxTrustStore(_logger, config, expectedTrustProfile: "development");
        var devRecord = devStore.AddOrUpdate("dev-phone", "Pixel Dev", spkiB64, new[] { "MEDIA" }, "3.0");
        Assert.Equal("development", devRecord.TrustProfile);
        Assert.True(File.Exists(Path.Combine(config.DataDir, "trust.dev.json")));

        var prodStore = new LinuxTrustStore(_logger, config, expectedTrustProfile: "production");
        Assert.Empty(prodStore.All());
        Assert.False(File.Exists(Path.Combine(config.DataDir, "trust.json")));

        // Even if trust.dev.json were copied over trust.json, production store must reject development records.
        File.Copy(Path.Combine(config.DataDir, "trust.dev.json"), Path.Combine(config.DataDir, "trust.json"), overwrite: true);
        File.Copy(Path.Combine(config.DataDir, "trust.dev.key"), Path.Combine(config.DataDir, "trust.key"), overwrite: true);

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(
            () => new LinuxTrustStore(_logger, config, expectedTrustProfile: "production"));
    }

    [Fact]
    public void AttestationPolicy_ProductionRejectsDevPackage_DevelopmentAcceptsDevPackages()
    {
        var prodPolicy = AndroidAttestationPolicy.LoadFromEnvironment();
        Assert.Equal("com.tether.phone", prodPolicy.ExpectedPackageName);
        Assert.DoesNotContain("com.tether.phone.dev", prodPolicy.AdditionalAllowedPackageNames ?? Array.Empty<string>());
        Assert.True(prodPolicy.RequireLockedBootloader);
        Assert.True(prodPolicy.RequireVerifiedBoot);
        Assert.Equal(AndroidSecurityLevel.StrongBox, prodPolicy.MinimumSecurityLevel);

        var devPolicy = AndroidAttestationPolicy.LoadForDevelopment();
        Assert.Equal("com.tether.phone.dev", devPolicy.ExpectedPackageName);
        Assert.Contains("com.tether.phone.bypass.dev", devPolicy.AdditionalAllowedPackageNames ?? Array.Empty<string>());
        Assert.False(devPolicy.RequireLockedBootloader);
        Assert.False(devPolicy.RequireVerifiedBoot);
        Assert.False(devPolicy.RequireRevocationList);
    }

    [Fact]
    public async Task ProductionPacketRouter_RejectsDevAttestationBypass_EvenWithValidIdentitySignature()
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = Path.Combine(_tempDir, "router-data"),
            RunDir = Path.Combine(_tempDir, "router-run"),
            LogDir = Path.Combine(_tempDir, "router-log"),
            PamSocketPath = Path.Combine(_tempDir, "router-run", "auth.sock"),
            AllowSoftwareSealingForTests = true,
            AllowDevelopmentPairing = true // Must still be ignored in production builds!
        };

        var sessionManager = new LinuxSessionManager(_logger);
        var tokenStore = new LinuxTokenStore();
        using var inputInjector = new LinuxUinputInjector(_logger);
        using var terminalManager = new LinuxTerminalManager(_logger);
        var adminManager = new LinuxAdminManager(_logger);
        using var pamServer = new LinuxPamAuthServer(_logger, config);
        var trustStore = new LinuxTrustStore(_logger, config);

        var router = new LinuxPacketRouter(
            sessionManager, tokenStore, inputInjector, terminalManager,
            adminManager, pamServer, _logger, trustStore, config);

        var eventBus = new InMemoryEventBus(_logger);
        using var identity = new LinuxIdentity(_logger, config);
        var deviceManager = new LinuxDeviceManager(_logger, trustStore);
        var pairingManager = new LinuxPairingManager(eventBus, _logger, identity, deviceManager, trustStore);

        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spkiB64 = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        string fp = LinuxTrustStore.ComputeFingerprintOrNull(spkiB64)!;
        var device = new LinuxDevice
        {
            DeviceId = "dev-1",
            DisplayName = "Dev Phone",
            PublicKeySpkiBase64 = spkiB64,
            Fingerprint = fp,
            Capabilities = new() { "MEDIA" }
        };

        using var pipe = new MemoryStream();
        var session = new LinuxSession(
            eventBus, _logger, identity, deviceManager, sessionManager, pairingManager, trustStore,
            (frame, s, ct) => router.RouteFrameAsync(frame, s, ct));
        session.SetStreamForTesting(pipe);
        session.SetDeviceForTesting(device);

        // Request attestation challenge
        byte[] reqBytes = Encoding.UTF8.GetBytes("""{"type":"ATTESTATION_CHALLENGE_REQUEST","requestId":"req-1"}""");
        await router.RouteFrameAsync(reqBytes, session, default);

        pipe.Position = 0;
        byte[] lenBuf = new byte[4];
        await pipe.ReadExactlyAsync(lenBuf);
        int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(lenBuf);
        byte[] challengeFrame = new byte[len];
        await pipe.ReadExactlyAsync(challengeFrame);
        using var challengeDoc = JsonDocument.Parse(challengeFrame);
        string challengeB64 = challengeDoc.RootElement.GetProperty("challenge").GetString()!;
        byte[] challengeBytes = Convert.FromBase64String(challengeB64);

        byte[] sig = phoneKey.SignData(challengeBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        pipe.SetLength(0);
        pipe.Position = 0;

        string bypassJson = JsonSerializer.Serialize(new
        {
            type = "ATTESTATION_RESPONSE",
            requestId = "req-1",
            devAttestationBypass = true,
            appId = "com.tether.phone.dev",
            challenge = challengeB64,
            signature = Convert.ToBase64String(sig)
        });
        await router.RouteFrameAsync(Encoding.UTF8.GetBytes(bypassJson), session, default);

        pipe.Position = 0;
        await pipe.ReadExactlyAsync(lenBuf);
        len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(lenBuf);
        byte[] resultFrame = new byte[len];
        await pipe.ReadExactlyAsync(resultFrame);
        using var resultDoc = JsonDocument.Parse(resultFrame);

#if TETHER_DEV_BUILD
        Assert.True(resultDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.True(session.Attestation.IsCurrentlyValid());
#else
        Assert.False(resultDoc.RootElement.GetProperty("success").GetBoolean());
        Assert.False(session.Attestation.IsCurrentlyValid());
#endif
    }

    [Fact]
    public void HandshakeResponse_ReportsCompiledBuildProfile()
    {
        var resp = new HandshakeResponse();
        Assert.Equal(BuildProfile.Name, resp.BuildProfile);
    }

    private sealed class NullTetherLogger : ITetherLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception? ex) { }
    }
}
