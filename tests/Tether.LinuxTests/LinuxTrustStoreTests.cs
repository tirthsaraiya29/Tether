using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public class LinuxTrustStoreTests : IDisposable
{
    private readonly string _testDir;
    private readonly LinuxDaemonConfig _config;
    private readonly ITetherLogger _logger;

    public LinuxTrustStoreTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "tether_trust_test_" + Guid.NewGuid().ToString("N"));
        _config = new LinuxDaemonConfig
        {
            DataDir = _testDir,
            RunDir = Path.Combine(_testDir, "run"),
            LogDir = Path.Combine(_testDir, "log")
        };
        _logger = new SerilogTetherLogger();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir)) Directory.Delete(_testDir, true);
        }
        catch { }
    }

    private static string GenerateFakeSpkiBase64()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void TrustStore_StartsEmpty()
    {
        var store = new LinuxTrustStore(_logger, _config);
        Assert.True(store.IsEmpty);
        Assert.Empty(store.All());
    }

    [Fact]
    public void TrustStore_AddOrUpdate_PersistsEncryptedOnDiskAndReloads()
    {
        string fakeSpki = GenerateFakeSpkiBase64();
        string expectedFingerprint = LinuxTrustStore.ComputeFingerprintOrNull(fakeSpki)!;

        var store1 = new LinuxTrustStore(_logger, _config);
        var entry = store1.AddOrUpdate("dev-1", "Test Pixel", fakeSpki, new[] { "MEDIA", "LOCK" }, "2.0");

        Assert.NotNull(entry);
        Assert.Equal("Test Pixel", entry.DisplayName);
        Assert.Equal(expectedFingerprint, entry.Fingerprint);
        Assert.False(store1.IsEmpty);
        Assert.Single(store1.All());

        string trustFile = Path.Combine(_config.DataDir, "trust.json");
        Assert.True(File.Exists(trustFile));
        byte[] rawBytes = File.ReadAllBytes(trustFile);
        Assert.True(rawBytes.Length > 32);
        Assert.Equal((byte)'T', rawBytes[0]);
        Assert.Equal((byte)'L', rawBytes[1]);
        Assert.Equal((byte)'T', rawBytes[2]);
        Assert.Equal((byte)'S', rawBytes[3]);

        var store2 = new LinuxTrustStore(_logger, _config);
        Assert.False(store2.IsEmpty);
        var reloaded = store2.FindByFingerprint(expectedFingerprint);
        Assert.NotNull(reloaded);
        Assert.Equal("Test Pixel", reloaded.DisplayName);
        Assert.Contains("MEDIA", reloaded.Capabilities);
        Assert.Contains("LOCK", reloaded.Capabilities);
        Assert.DoesNotContain("POWER_ELEVATED", reloaded.Capabilities);
    }

    [Fact]
    public void TrustStore_MigratesLegacyBroadGrantsToLeastPrivilege()
    {
        string spki = GenerateFakeSpkiBase64();
        string fingerprint = LinuxTrustStore.ComputeFingerprintOrNull(spki)!;
        string trustFile = Path.Combine(_config.DataDir, "trust.json");
        Directory.CreateDirectory(_config.DataDir);

        var legacy = new[]
        {
            new TrustedPhoneRecord
            {
                DeviceId = "legacy-phone",
                DisplayName = "Legacy Phone",
                PublicKeySpkiBase64 = spki,
                Fingerprint = fingerprint,
                Capabilities = new System.Collections.Generic.List<string>
                {
                    "MEDIA", "NOTIFICATIONS", "LOCK", "FILES", "APP_LAUNCH",
                    "INPUT", "TERMINAL", "APP_MANAGEMENT", "POWER_ELEVATED",
                    "LINUX_ADMIN", "ADMIN", "*"
                }
            }
        };
        File.WriteAllText(trustFile, System.Text.Json.JsonSerializer.Serialize(legacy));

        var migratedStore = new LinuxTrustStore(_logger, _config);
        var migrated = migratedStore.FindByFingerprint(fingerprint);

        Assert.NotNull(migrated);
        Assert.Equal(LinuxTrustStore.CurrentCapabilityConsentVersion, migrated!.CapabilityConsentVersion);
        Assert.Contains("MEDIA", migrated.Capabilities);
        Assert.Contains("NOTIFICATIONS", migrated.Capabilities);
        Assert.Contains("LOCK", migrated.Capabilities);
        Assert.DoesNotContain("FILES", migrated.Capabilities);
        Assert.DoesNotContain("APP_LAUNCH", migrated.Capabilities);
        Assert.DoesNotContain("INPUT", migrated.Capabilities);
        Assert.DoesNotContain("TERMINAL", migrated.Capabilities);
        Assert.DoesNotContain("APP_MANAGEMENT", migrated.Capabilities);
        Assert.DoesNotContain("POWER_ELEVATED", migrated.Capabilities);
        Assert.DoesNotContain("LINUX_ADMIN", migrated.Capabilities);
        Assert.DoesNotContain("ADMIN", migrated.Capabilities);
        Assert.DoesNotContain("*", migrated.Capabilities);

        var reloaded = new LinuxTrustStore(_logger, _config).FindByFingerprint(fingerprint);
        Assert.NotNull(reloaded);
        Assert.DoesNotContain("LINUX_ADMIN", reloaded!.Capabilities);
    }

    [Fact]
    public void TrustStore_Remove_DeletesRecordAndSaves()
    {
        string fakeSpki = GenerateFakeSpkiBase64();
        string fp = LinuxTrustStore.ComputeFingerprintOrNull(fakeSpki)!;

        var store = new LinuxTrustStore(_logger, _config);
        store.AddOrUpdate("dev-1", "Phone", fakeSpki, new[] { "MEDIA" }, "2.0");
        Assert.False(store.IsEmpty);

        bool removed = store.Remove(fp);
        Assert.True(removed);
        Assert.True(store.IsEmpty);

        var storeReload = new LinuxTrustStore(_logger, _config);
        Assert.True(storeReload.IsEmpty);
    }

    [Fact]
    public void TrustStore_RejectsTamperedOrCorruptedFingerprint()
    {
        string fakeSpki = GenerateFakeSpkiBase64();
        string realFp = LinuxTrustStore.ComputeFingerprintOrNull(fakeSpki)!;

        var store = new LinuxTrustStore(_logger, _config);
        store.AddOrUpdate("dev-1", "Phone", fakeSpki, new[] { "MEDIA" }, "2.0");

        string trustFile = Path.Combine(_config.DataDir, "trust.json");
        var forgedList = new[]
        {
            new TrustedPhoneRecord
            {
                DeviceId = "forged-id",
                DisplayName = "Forged Phone",
                PublicKeySpkiBase64 = fakeSpki,
                Fingerprint = "AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99",
                PairedAtUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow,
                Capabilities = new System.Collections.Generic.List<string> { "FILES" }
            }
        };
        File.WriteAllText(trustFile, System.Text.Json.JsonSerializer.Serialize(forgedList));

        var storeTampered = new LinuxTrustStore(_logger, _config);
        Assert.True(storeTampered.IsEmpty);
    }

    [Fact]
    public void TrustStore_CreatesProtectedMasterKey_AndBackupCopy()
    {
        string fakeSpki = GenerateFakeSpkiBase64();
        var store = new LinuxTrustStore(_logger, _config);
        store.AddOrUpdate("dev-1", "Phone", fakeSpki, new[] { "MEDIA" }, "2.0");

        string keyFile = Path.Combine(_config.DataDir, "trust.key");
        Assert.True(File.Exists(keyFile));
        byte[] sealedKey = File.ReadAllBytes(keyFile);
        Assert.True(sealedKey.Length > 32);
        Assert.True(
            sealedKey.AsSpan(0, 4).SequenceEqual("T2LN"u8) ||
            sealedKey.AsSpan(0, 4).SequenceEqual("S3LN"u8));

        byte[] unsealedKey = Tpm2LinuxSealer.UnsealSecret(sealedKey, "tether-linux-trust", Path.Combine(_config.DataDir, "secret-sealing.key"));
        try
        {
            Assert.Equal(32, unsealedKey.Length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(unsealedKey);
        }

        store.AddOrUpdate("dev-1", "Phone Renamed", fakeSpki, new[] { "MEDIA", "FILES" }, "2.0");
        string backupFile = Path.Combine(_config.DataDir, "trust.json.bak");
        Assert.True(File.Exists(backupFile));
    }
    [Fact]
    public void TrustStore_ClearPurgesBackupAndRotatesMasterKey()
    {
        string spki = GenerateFakeSpkiBase64();
        var store = new LinuxTrustStore(_logger, _config);
        store.AddOrUpdate("dev-1", "Phone", spki, new[] { "MEDIA" }, "2.0");
        store.AddOrUpdate("dev-1", "Renamed Phone", spki, new[] { "MEDIA" }, "2.0");

        string keyFile = Path.Combine(_config.DataDir, "trust.key");
        string backupFile = Path.Combine(_config.DataDir, "trust.json.bak");
        Assert.True(File.Exists(backupFile));
        byte[] previousKey = File.ReadAllBytes(keyFile);
        string sealingKeyFile = Path.Combine(_config.DataDir, "secret-sealing.key");
        byte[] previousSealingKey = File.ReadAllBytes(sealingKeyFile);

        store.Clear();

        Assert.True(store.IsEmpty);
        Assert.False(File.Exists(backupFile));
        Assert.True(File.Exists(keyFile));
        Assert.NotEqual(Convert.ToBase64String(previousKey), Convert.ToBase64String(File.ReadAllBytes(keyFile)));
        Assert.True(File.Exists(sealingKeyFile));
        Assert.NotEqual(Convert.ToBase64String(previousSealingKey), Convert.ToBase64String(File.ReadAllBytes(sealingKeyFile)));
        Assert.True(new LinuxTrustStore(_logger, _config).IsEmpty);
    }

}
