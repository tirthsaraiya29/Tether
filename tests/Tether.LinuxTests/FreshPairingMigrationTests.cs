using System;
using System.IO;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Security;
using Tether.Shared.Logging;
using Xunit;

namespace Tether.LinuxTests;

public sealed class FreshPairingMigrationTests : IDisposable
{
    private readonly string _testDir;
    private readonly LinuxDaemonConfig _config;
    private readonly ITetherLogger _logger = new SerilogTetherLogger();

    public FreshPairingMigrationTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "tether_migration_test_" + Guid.NewGuid().ToString("N"));
        _config = new LinuxDaemonConfig
        {
            DataDir = _testDir,
            RunDir = Path.Combine(_testDir, "run"),
            LogDir = Path.Combine(_testDir, "log"),
            AllowSoftwareSealingForTests = true,
        };
        _config.EnsureDirectories();
    }

    [Fact]
    public void FreshPairingMigration_RevokesTrustOnce_AndPreservesHybridIdentityAndWrappingKeys()
    {
        var trust = new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config);
        using var identityKey = System.Security.Cryptography.ECDsa.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(identityKey.ExportSubjectPublicKeyInfo());
        trust.AddOrUpdate("phone-1", "Phone", spki, new[] { "MEDIA" }, "2.0");

        string trustKeyPath = Path.Combine(_config.DataDir, "trust.key");
        string sealingKeyPath = Path.Combine(_config.DataDir, "secret-sealing.key");
        byte[] trustKeyBefore = File.ReadAllBytes(trustKeyPath);
        byte[] sealingKeyBefore = File.ReadAllBytes(sealingKeyPath);
        File.WriteAllText(Path.Combine(_config.DataDir, "identity.pfx"), "hybrid-identity");
        File.WriteAllText(Path.Combine(_config.DataDir, "identity.key"), "hybrid-identity-key");
        File.WriteAllText(Path.Combine(_config.DataDir, "user-settings.json"), "{\"theme\":\"dark\"}");

        FreshPairingMigration.Apply(_config, _logger);

        Assert.True(new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config).IsEmpty);
        Assert.Equal(trustKeyBefore, File.ReadAllBytes(trustKeyPath));
        Assert.Equal(sealingKeyBefore, File.ReadAllBytes(sealingKeyPath));
        Assert.Equal("hybrid-identity", File.ReadAllText(Path.Combine(_config.DataDir, "identity.pfx")));
        Assert.Equal("hybrid-identity-key", File.ReadAllText(Path.Combine(_config.DataDir, "identity.key")));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(_config.DataDir, "user-settings.json")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(_config.DataDir, "security-migration.version")));

        var afterMigration = new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config);
        afterMigration.AddOrUpdate("phone-2", "New Phone", spki, new[] { "MEDIA" }, "2.0");
        File.WriteAllText(Path.Combine(_config.DataDir, "identity.pfx"), "new-identity");
        FreshPairingMigration.Apply(_config, _logger);
        Assert.Single(new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config).All());
        Assert.Equal("new-identity", File.ReadAllText(Path.Combine(_config.DataDir, "identity.pfx")));
    }

    [Fact]
    public void FreshPairingMigration_RemovesLegacyPlaintextTrustButPreservesIdentityAndSealingKey()
    {
        File.WriteAllText(Path.Combine(_config.DataDir, "trust.json"), "[]");
        File.WriteAllText(Path.Combine(_config.DataDir, "identity.pfx"), "current-identity");
        File.WriteAllText(Path.Combine(_config.DataDir, "secret-sealing.key"), "current-sealing-key");

        FreshPairingMigration.Apply(_config, _logger);

        Assert.False(File.Exists(Path.Combine(_config.DataDir, "trust.json")));
        Assert.Equal("current-identity", File.ReadAllText(Path.Combine(_config.DataDir, "identity.pfx")));
        Assert.Equal("current-sealing-key", File.ReadAllText(Path.Combine(_config.DataDir, "secret-sealing.key")));
    }

    [Fact]
    public void FreshPairingMigration_ClearsDevelopmentTrustStoreWithProfileBinding()
    {
        var devTrust = new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config, "development");
        using var identityKey = System.Security.Cryptography.ECDsa.Create(
            System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(identityKey.ExportSubjectPublicKeyInfo());
        devTrust.AddOrUpdate("dev-phone", "Dev Phone", spki, new[] { "MEDIA" }, "3.0");
        Assert.False(devTrust.IsEmpty);

        FreshPairingMigration.Apply(_config, _logger);

        var reloaded = new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config, "development");
        Assert.True(reloaded.IsEmpty);
    }

    [Fact]
    public void FreshPairingMigration_RemovesCorruptTltsTrustFileWithoutBricking()
    {
        string trustFile = Path.Combine(_config.DataDir, "trust.json");
        string trustKeyFile = Path.Combine(_config.DataDir, "trust.key");
        File.WriteAllBytes(trustFile, new byte[] { (byte)'T', (byte)'L', (byte)'T', (byte)'S', 1, 2, 3, 4 });
        File.WriteAllBytes(trustKeyFile, new byte[] { 9, 8, 7, 6 });

        FreshPairingMigration.Apply(_config, _logger);

        Assert.False(File.Exists(trustFile));
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(trustKeyFile));
        Assert.True(new Tether.LinuxDaemon.Trust.LinuxTrustStore(_logger, _config).IsEmpty);
    }

    [Fact]
    public void FreshPairingMigration_RejectsSymlinkedTrustFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        string target = Path.Combine(_testDir, "real-trust.json");
        File.WriteAllText(target, "[]");
        File.CreateSymbolicLink(Path.Combine(_testDir, "trust.json"), target);

        Assert.Throws<IOException>(() => FreshPairingMigration.Apply(_config, _logger));
        Assert.True(File.Exists(target));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_testDir)) Directory.Delete(_testDir, recursive: true); } catch { }
    }
}
