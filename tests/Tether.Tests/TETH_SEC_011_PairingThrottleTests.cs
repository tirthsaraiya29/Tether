using System;
using System.IO;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Xunit;

namespace Tether.Tests;

public class TETH_SEC_011_PairingThrottleTests
{
    private static (PairingManager manager, TrustStore trust, string dir, WindowsIdentity identity) Create()
    {
        var logger = new TestLogger();
        string dir = Path.Combine(Path.GetTempPath(), "tether_pair_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var trust = new TrustStore(logger, dir);
        var deviceManager = new DeviceManager(logger, trust);
        var identity = new WindowsIdentity(logger);
        var manager = new PairingManager(new InMemoryEventBus(logger), logger, identity, deviceManager);
        return (manager, trust, dir, identity);
    }

    [Fact]
    public void SourceThrottle_BlocksAfterRepeatedFailures_ButNotOtherSources()
    {
        var (manager, _, dir, identity) = Create();
        try
        {
            Assert.False(manager.IsSourceThrottled("203.0.113.9"));

            for (int i = 0; i < PairingManager.MaxFailuresPerSource; i++)
            {
                manager.RecordSourceFailure("203.0.113.9");
            }

            Assert.True(manager.IsSourceThrottled("203.0.113.9"));
            Assert.False(manager.IsSourceThrottled("198.51.100.4"));
            Assert.False(manager.IsSourceThrottled(""));
        }
        finally
        {
            identity.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void PairingLimits_AreBounded()
    {
        Assert.True(PairingManager.MaxPendingGlobal <= 64);
        Assert.True(PairingManager.MaxPendingPerPhone <= 4);
        Assert.Equal(3, PairingManager.MaxFailedAttempts);
        Assert.True(PairingManager.ExpirationSeconds <= 300);
    }
}
