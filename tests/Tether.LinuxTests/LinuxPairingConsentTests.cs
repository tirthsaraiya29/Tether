using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Tether.EventBus;
using Tether.LinuxDaemon.Common;
using Tether.LinuxDaemon.Config;
using Tether.LinuxDaemon.Devices;
using Tether.LinuxDaemon.Pairing;
using Tether.LinuxDaemon.Security;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;
using Tether.Shared.Pairing;
using Tether.Shared.Security;
using Xunit;
namespace Tether.LinuxTests;
public sealed class LinuxPairingConsentTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SerilogTetherLogger _logger = new();
    public LinuxPairingConsentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tether-consent-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
    private (LinuxIdentity Identity, LinuxTrustStore TrustStore, LinuxDeviceManager DeviceManager, LinuxPairingManager PairingManager) CreateHarness()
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
        var pairingManager = new LinuxPairingManager(new InMemoryEventBus(_logger), _logger, identity, deviceManager, trustStore);
        return (identity, trustStore, deviceManager, pairingManager);
    }
    private static async Task<LinuxPairingCompletion> RunJpakeToCompletionAsync(
        LinuxIdentity hostIdentity,
        LinuxPairingManager pairingManager,
        string requestedCaps,
        CancellationToken ct = default)
    {
        using var phoneKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string phoneSpki = Convert.ToBase64String(phoneKey.ExportSubjectPublicKeyInfo());
        byte[] phonePqcSeed = MlDsa87Signature.GenerateSeed();
        string phonePqcPub = Convert.ToBase64String(MlDsa87Signature.GetPublicKey(phonePqcSeed));
        var (pending, response, _) = pairingManager.CreatePairingResponse(
            hostIdentity.DeviceId,
            hostIdentity.DeviceName,
            hostIdentity.GetPublicKeySpkiBase64(),
            TetherCapabilities.FormatLinuxSupported(),
            phoneSpki,
            "Pixel 9 Pro",
            "init-bytes"u8.ToArray(),
            PakeProtocol.Version,
            phoneCapabilities: requestedCaps,
            pqc: true,
            hybridX25519Pub: Convert.ToBase64String(new byte[32]),
            hybridMlKem1024Ct: Convert.ToBase64String(new byte[1568]),
            phonePqcPublicKeyBase64: phonePqcPub,
            clientNonce: new byte[32]);
        string phoneFp = LinuxTrustStore.ComputeFingerprintOrNull(phoneSpki)!;
        var client = PakeProtocol.CreateParticipant(PakeProtocol.PhoneParticipantId(phoneFp), pending.Pin);
        var cRound1 = PakeProtocol.ToWire(client.CreateRound1PayloadToSend());
        client.ValidateRound1PayloadReceived(PakeProtocol.FromWire(response.PakeRound1!));
        Assert.True(pairingManager.TryProcessPakeRound1(
            pending.RequestId, cRound1, out var sRound2, out _, out _, out _));
        var cRound2 = PakeProtocol.ToWire(client.CreateRound2PayloadToSend());
        client.ValidateRound2PayloadReceived(PakeProtocol.FromWire(sRound2!));
        var km = client.CalculateKeyingMaterial();
        var cRound3 = PakeProtocol.ToWire(client.CreateRound3PayloadToSend(km));
        byte[] authKey = PakeProtocol.DeriveAuthKey(
            km, pending.TranscriptHash, pending.RequestId,
            hostIdentity.GetPublicKeySpkiDer(), pending.PhoneSpkiDer);
        byte[] sig = phoneKey.SignData(authKey, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        byte[] pqcSig = MlDsa87Signature.Sign(phonePqcSeed, authKey);
        CryptographicOperations.ZeroMemory(phonePqcSeed);
        CryptographicOperations.ZeroMemory(authKey);
        return await pairingManager.CompletePakeAsync(
            pending.RequestId,
            cRound2,
            cRound3,
            Convert.ToBase64String(sig),
            Convert.ToBase64String(pqcSig),
            ct);
    }
    [Fact]
    public async Task Consent_HeadlessSession_DeniesSensitiveAndGrantsSafeOnly()
    {
        var (identity, trustStore, _, pairingManager) = CreateHarness();
        using var _ = identity;
        pairingManager.SessionInfoProviderForTesting = () => new LinuxSessionInfo
        {
            SessionId = "",
            Uid = 1000,
            UserName = Environment.UserName,
            DisplayServer = DisplayServer.Headless,
            IsActive = false
        };
        var result = await RunJpakeToCompletionAsync(identity, pairingManager, "FILES,INPUT,LINUX_ADMIN");
        Assert.True(result.Success);
        Assert.Equal("UNAVAILABLE_HEADLESS", result.ConsentStatus);
        Assert.Empty(trustStore.All());
        Assert.NotNull(result.PendingRecord);
        Assert.Equal(new[] { "MEDIA", "NOTIFICATIONS", "LOCK" }, result.PendingRecord!.Capabilities);
    }
    [Fact]
    public async Task Consent_LockedSession_DeniesSensitiveCapabilities()
    {
        var (identity, trustStore, _, pairingManager) = CreateHarness();
        using var _ = identity;
        pairingManager.SessionInfoProviderForTesting = () => new LinuxSessionInfo
        {
            SessionId = "2",
            Uid = 1000,
            UserName = Environment.UserName,
            DisplayServer = DisplayServer.Wayland,
            WaylandDisplay = "wayland-0",
            IsActive = true,
            IsLocked = true,
            SessionClass = "user"
        };
        var result = await RunJpakeToCompletionAsync(identity, pairingManager, "FILES,TERMINAL");
        Assert.True(result.Success);
        Assert.Equal("SESSION_LOCKED", result.ConsentStatus);
        Assert.Empty(trustStore.All());
        Assert.NotNull(result.PendingRecord);
        Assert.Equal(new[] { "MEDIA", "NOTIFICATIONS", "LOCK" }, result.PendingRecord!.Capabilities);
    }
    [Fact]
    public async Task Consent_SessionChangesDuringPrompt_DeniesSensitiveCapabilities()
    {
        var (identity, trustStore, _, pairingManager) = CreateHarness();
        using var _ = identity;
        int callCount = 0;
        pairingManager.SessionInfoProviderForTesting = () =>
        {
            callCount++;
            return new LinuxSessionInfo
            {
                SessionId = callCount == 1 ? "2" : "3",
                Uid = 1000,
                UserName = Environment.UserName,
                DisplayServer = DisplayServer.X11,
                DisplayName = ":0",
                IsActive = true,
                IsLocked = false,
                SessionClass = "user"
            };
        };
        pairingManager.ConsentPromptHandlerForTesting = (_, caps, _, _) =>
            Task.FromResult<(IReadOnlyList<string>, string, string)>((caps, "GRANTED", "Approved"));
        var result = await RunJpakeToCompletionAsync(identity, pairingManager, "FILES,INPUT");
        Assert.True(result.Success);
        Assert.Equal("SESSION_CHANGED", result.ConsentStatus);
        Assert.Empty(trustStore.All());
        Assert.NotNull(result.PendingRecord);
        Assert.Equal(new[] { "MEDIA", "NOTIFICATIONS", "LOCK" }, result.PendingRecord!.Capabilities);
    }
    [Fact]
    public async Task Consent_UnlockedSessionApproved_GrantsRequestedCapabilities()
    {
        var (identity, trustStore, _, pairingManager) = CreateHarness();
        using var _ = identity;
        pairingManager.SessionInfoProviderForTesting = () => new LinuxSessionInfo
        {
            SessionId = "2",
            Uid = 1000,
            UserName = Environment.UserName,
            DisplayServer = DisplayServer.Wayland,
            WaylandDisplay = "wayland-0",
            IsActive = true,
            IsLocked = false,
            SessionClass = "user"
        };
        pairingManager.ConsentPromptHandlerForTesting = (_, caps, _, _) =>
            Task.FromResult<(IReadOnlyList<string>, string, string)>((caps, "GRANTED", "All requested permissions approved."));
        var result = await RunJpakeToCompletionAsync(identity, pairingManager, "FILES,INPUT");
        Assert.True(result.Success);
        Assert.Equal("GRANTED", result.ConsentStatus);
        Assert.Empty(trustStore.All());
        Assert.NotNull(result.PendingRecord);
        Assert.Contains("FILES", result.PendingRecord!.Capabilities);
        Assert.Contains("INPUT", result.PendingRecord.Capabilities);
    }
}
