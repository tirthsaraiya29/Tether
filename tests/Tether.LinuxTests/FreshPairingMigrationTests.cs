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
            LogDir = Path.Combine(_testDir, "log")
        };
        _config.EnsureDirectories();
    }

    [Fact]
    public void FreshPairingMigration_PurgesOldIdentityTrustAndWrappingFiles_AndPreservesOtherData()
    {
        string[] staleFiles =
        {
            "identity.pfx", "identity.key", "identity.pfx.tmp", "identity.key.tmp",
            "trust.json", "trust.json.bak", "trust.key", "trust.key.tmp",
            "secret-sealing.key", "secret-sealing.key.tmp", "paired_devices_cache.json"
        };
        foreach (string name in staleFiles)
            File.WriteAllText(Path.Combine(_config.DataDir, name), "old-secret-or-trust");

        File.WriteAllText(Path.Combine(_config.DataDir, "user-settings.json"), "{\"theme\":\"dark\"}");
        File.WriteAllText(Path.Combine(_config.DataDir, "trust_old.tmp"), "temporary trust data");

        FreshPairingMigration.Apply(_config, _logger);

        foreach (string name in staleFiles)
            Assert.False(File.Exists(Path.Combine(_config.DataDir, name)), $"Expected {name} to be purged.");
        Assert.False(File.Exists(Path.Combine(_config.DataDir, "trust_old.tmp")));
        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(_config.DataDir, "user-settings.json")));
        Assert.Equal("1", File.ReadAllText(Path.Combine(_config.DataDir, "security-migration.version")));

        // The migration is versioned and idempotent; it must not erase newly-created identity
        // material on every subsequent daemon start.
        string newIdentity = Path.Combine(_config.DataDir, "identity.pfx");
        File.WriteAllText(newIdentity, "new-identity");
        FreshPairingMigration.Apply(_config, _logger);
        Assert.Equal("new-identity", File.ReadAllText(newIdentity));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_testDir)) Directory.Delete(_testDir, recursive: true); } catch { }
    }
}
