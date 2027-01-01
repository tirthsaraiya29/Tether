using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.IO;
using Tether.CommunicationService.Devices;
using Tether.CommunicationService.Pairing;
using Tether.CommunicationService.Protocol;
using Tether.CommunicationService.Security;
using Tether.CommunicationService.Trust;
using Tether.EventBus;
using Tether.Shared.Pairing;
using Tether.Shared.Protocol;
using Tether.Shared.Security;
using Xunit;
namespace Tether.Tests;
public class TETH_SEC_011_PairingThrottleTests
{
    private static (PairingManager manager, TrustStore trust, string dir, WindowsIdentity identity) Create(int maxFailuresGlobal = PairingThrottleStore.MaxFailuresGlobal)
    {
        var logger = new TestLogger();
        string dir = Path.Combine(Path.GetTempPath(), "tether_pair_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var trust = new TrustStore(logger, dir);
        var deviceManager = new DeviceManager(logger, trust);
        var identity = WindowsIdentity.CreateForTesting(logger);
        var manager = new PairingManager(new InMemoryEventBus(logger), logger, identity, deviceManager,
            throttleStatePath: Path.Combine(dir, "pairing_throttle.json"),
            maxFailuresGlobal: maxFailuresGlobal);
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
    public void ConcurrentPairingCreation_CannotExceedPerPhonePendingLimit()
    {
        var (manager, _, dir, identity) = Create();
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        manager.CapabilityApprover = _ => Array.Empty<string>();
        var statuses = new ConcurrentBag<string>();
        string phoneSpki = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        string hostSpki = identity.GetPublicKeySpkiBase64();
        byte[] phonePqcSeed = MlDsa87Signature.GenerateSeed();
        string phonePqcPublicKey = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(phonePqcSeed));
        try
        {
            Parallel.For(0, 64, i =>
            {
                var result = manager.CreatePairingResponse(
                    identity.DeviceId,
                    identity.DeviceName,
                    hostSpki,
                    "FILES,NOTIFICATIONS,MEDIA,APP_LAUNCH",
                    phoneSpki,
                    "CapacityTestPhone",
                    new byte[] { 1, 2, 3, 4 },
                    phoneCapabilities: "",
                    source: "192.0.2.40",
                    pakeVersion: PakeProtocol.Version,
                    pqc: true,
                    hybridX25519Pub: Convert.ToBase64String(new byte[32]),
                    hybridMlKem1024Ct: Convert.ToBase64String(new byte[1568]),
                    phonePqcPublicKeyBase64: phonePqcPublicKey,
                    clientNonce: new byte[32]);
                statuses.Add(result.response.Status);
            });
            Assert.Equal(PairingManager.MaxPendingPerPhone,
                statuses.Count(status => status == HandshakeStatus.PairingPending));
            Assert.Equal(64 - PairingManager.MaxPendingPerPhone,
                statuses.Count(status => status == HandshakeStatus.PairingDenied));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(phonePqcSeed);
            identity.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
    [Fact]
    public void SourceFailureTracking_IsBoundedAndFailsClosedWhenFull()
    {
        var (manager, _, dir, identity) = Create(maxFailuresGlobal: 10_000);
        try
        {
            for (int i = 0; i < PairingManager.MaxTrackedFailureSources; i++)
                manager.RecordSourceFailure($"198.51.{i / 256}.{i % 256}");
            Assert.True(manager.IsSourceThrottled("203.0.113.250"));
            Assert.False(manager.IsSourceThrottled("198.51.0.1"));
            for (int i = 0; i < PairingManager.MaxFailuresPerSource - 1; i++)
                manager.RecordSourceFailure("198.51.0.1");
            Assert.True(manager.IsSourceThrottled("198.51.0.1"));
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
