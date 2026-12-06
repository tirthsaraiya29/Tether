using System;
using System.IO;
using Tether.LinuxDaemon.FileTransfer;
using Tether.Shared.Security;
using Xunit;

namespace Tether.LinuxTests;

public sealed class LinuxSecurityHardeningTests
{
    [Fact]
    public void LinuxTokenStore_StripsWildcard_RejectsUnbound_AndRevokesForDevice()
    {
        var store = new LinuxTokenStore();
        string unbound = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: null, capabilities: new[] { "*", "FILES" });
        Assert.False(store.ValidateToken(unbound, "FILES", "DEVICE_A"));
        Assert.False(store.ValidateToken(unbound, "*", "DEVICE_A"));

        string boundA = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: "DEVICE_A", capabilities: new[] { "*", "FILES" });
        string boundB = store.GenerateToken(TimeSpan.FromMinutes(10), deviceFingerprint: "DEVICE_B", capabilities: new[] { "FILES" });
        Assert.False(store.ValidateToken(boundA, "*", "DEVICE_A"));
        Assert.True(store.ValidateToken(boundA, "FILES", "DEVICE_A"));
        Assert.False(store.ValidateToken(boundA, "FILES", "DEVICE_B"));

        store.RevokeDeviceTokens("DEVICE_A");
        Assert.False(store.ValidateToken(boundA, "FILES", "DEVICE_A"));
        Assert.True(store.ValidateToken(boundB, "FILES", "DEVICE_B"));
    }

    [Fact]
    public void PairingThrottleStore_PersistsAcrossDaemonRestarts()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"tether_linux_throttle_{Guid.NewGuid():N}.json");
        try
        {
            var now = DateTimeOffset.UtcNow;
            var store1 = new PairingThrottleStore(tempFile);
            store1.RecordFailure("192.168.1.77", now);
            store1.RecordFailure("192.168.1.77", now);
            store1.RecordFailure("192.168.1.77", now);

            var store2 = new PairingThrottleStore(tempFile);
            Assert.True(store2.IsThrottled("192.168.1.77", now.AddSeconds(1)));
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }
}
