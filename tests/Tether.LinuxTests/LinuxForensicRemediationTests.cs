using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Discovery;
using Tether.LinuxDaemon.FileTransfer;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Pairing;
using Tether.Shared.Security;
using Xunit;
namespace Tether.LinuxTests;
public sealed class LinuxForensicRemediationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly NullLogger _logger = new();
    private sealed class NullLogger : ITetherLogger
    {
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void Error(string message, Exception? ex) { }
    }
    public LinuxForensicRemediationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tether_forensic_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }
    [Theory]
    [InlineData("/api/fs/list", "FILES")]
    [InlineData("/api/fs/upload", "FILES")]
    [InlineData("/api/desktop/stream", "INPUT")]
    [InlineData("/api/desktop/screenshot", "INPUT")]
    [InlineData("/api/desktop/windows", "APP_MANAGEMENT")]
    [InlineData("/api/apps/catalog", "APP_MANAGEMENT")]
    public void RequiredCapabilityForPath_MapsEachEndpoint(string path, string expected)
    {
        Assert.Equal(expected, LinuxFileTransferServer.RequiredCapabilityForPath(path));
    }
    [Fact]
    public void RequiredCapabilityForPath_UnknownApiFailsClosed()
    {
        Assert.Null(LinuxFileTransferServer.RequiredCapabilityForPath("/api/unknown/route"));
    }
    [Fact]
    public async Task TokenStore_MaxUsesOne_IsEnforcedAtomicallyUnderConcurrency()
    {
        var store = new LinuxTokenStore();
        string token = store.GenerateToken(TimeSpan.FromMinutes(5), "device-1", new[] { "FILES" }, maxUses: 1);
        int successes = 0;
        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            if (store.ValidateAndConsumeToken(token, "FILES", "device-1", out LinuxTokenInfo? _))
                Interlocked.Increment(ref successes);
        }));
        await Task.WhenAll(tasks);
        Assert.Equal(1, successes);
    }
    [Fact]
    public void ValidateFsTarget_RejectsHiddenDotPathSegments()
    {
        string normal = Path.Combine(_tempDir, "Downloads");
        Directory.CreateDirectory(normal);
        string normalFile = Path.Combine(normal, "report.txt");
        File.WriteAllText(normalFile, "ok");
        Assert.True(LinuxFileTransferServer.ValidateFsTarget(normalFile, _tempDir));
        string dotDir = Path.Combine(_tempDir, ".ssh");
        Directory.CreateDirectory(dotDir);
        string secretFile = Path.Combine(dotDir, "id_rsa");
        File.WriteAllText(secretFile, "secret");
        Assert.False(LinuxFileTransferServer.ValidateFsTarget(secretFile, _tempDir));
    }
    [Fact]
    public void IsPathSafe_RejectsDanglingSymlinkAndSymlinkLoop()
    {
        if (!OperatingSystem.IsLinux()) return;
        string safeDir = Path.Combine(_tempDir, "safe");
        Directory.CreateDirectory(safeDir);
        string dangling = Path.Combine(safeDir, "dangling");
        File.CreateSymbolicLink(dangling, Path.Combine(_tempDir, "outside-missing"));
        Assert.False(LinuxFileTransferServer.IsPathSafe(dangling, _tempDir));
        string loopA = Path.Combine(safeDir, "loopA");
        string loopB = Path.Combine(safeDir, "loopB");
        File.CreateSymbolicLink(loopA, loopB);
        File.CreateSymbolicLink(loopB, loopA);
        Assert.False(LinuxFileTransferServer.IsPathSafe(Path.Combine(loopA, "child"), _tempDir));
    }
    [Fact]
    public void PairingParticipantId_IsHostNeutralAcrossPlatforms()
    {
        string id = PakeProtocol.ServerParticipantId("AA:BB:CC");
        Assert.Equal("TETHER-HOST:AA:BB:CC", id);
        Assert.DoesNotContain("WINDOWS", id, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void ZeroByteTrustStore_FailsClosedInsteadOfLoadingEmpty()
    {
        var config = new LinuxDaemonConfig
        {
            DataDir = _tempDir,
            RunDir = Path.Combine(_tempDir, "run"),
            LogDir = Path.Combine(_tempDir, "log"),
            AllowSoftwareSealingForTests = true
        };
        config.EnsureDirectories();
        File.WriteAllBytes(Path.Combine(_tempDir, "trust.json"), Array.Empty<byte>());
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(
            () => new LinuxTrustStore(_logger, config));
    }
    [Fact]
    public void TlsClientCertificateBinding_UsesUtcValidityWindow()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=TetherUtcTest", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var valid = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
        using var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
        Assert.True(TlsClientCertificateBinding.IsValid(valid, spki));
        Assert.False(TlsClientCertificateBinding.IsValid(expired, spki));
    }
    [Fact]
    public void FallbackCredentials_RejectUnicodeDigitsAndOversizedPasswords()
    {
        Assert.False(FallbackCredentialValidator.ValidatePin("١٢٣٤٥٦٧٨").IsValid);
        Assert.False(FallbackCredentialValidator.ValidatePassword(new string('A', 257) + "a1!").IsValid);
    }
    [Fact]
    public void DiscoveryRejectsWireGuardFalsePositiveInterfaceTokens()
    {
        Assert.False(LinuxUdpDiscovery.IsAllowedInterface(
            "wg0", "WireGuard tunnel", NetworkInterfaceType.Ethernet, OperationalStatus.Up));
        Assert.True(LinuxUdpDiscovery.IsAllowedInterface(
            "wlan0", "Intel Wireless", NetworkInterfaceType.Ethernet, OperationalStatus.Up));
    }
}
