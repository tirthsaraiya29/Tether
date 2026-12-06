using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Tether.CommunicationService.Transport;
using Tether.CommunicationService.Trust;
using Tether.Shared.Logging;

namespace Tether.CommunicationService.Devices;

/// <summary>
/// Thread-safe registry of persistent TetherDevice instances.
/// Hydrates paired devices from TrustStore on startup and manages online/offline state.
/// </summary>
public sealed class DeviceManager
{
    private readonly ITetherLogger _logger;
    private readonly TrustStore _trustStore;
    private readonly ConcurrentDictionary<string, TetherDevice> _devicesByFingerprint = new(StringComparer.OrdinalIgnoreCase);

    public DeviceManager(ITetherLogger logger, TrustStore trustStore)
    {
        _logger = logger;
        _trustStore = trustStore;
        HydrateFromTrustStore();
    }

    /// <summary>
    /// Loads all paired devices from TrustStore into memory on startup.
    /// All devices initially start in Disconnected state.
    /// </summary>
    public void HydrateFromTrustStore()
    {
        var pairedList = _trustStore.All();
        int count = 0;

        foreach (var trusted in pairedList)
        {
            var caps = trusted.Capabilities.ToList();

            var device = new TetherDevice
            {
                DeviceId = trusted.DeviceId,
                DisplayName = trusted.DisplayName,
                PublicKeySpkiBase64 = trusted.PublicKeySpkiBase64,
                PqcPublicKeyBase64 = trusted.PqcPublicKeyBase64,
                UnlockPublicKeySpkiBase64 = trusted.UnlockPublicKeySpkiBase64,
                Fingerprint = trusted.Fingerprint,
                TrustState = DeviceTrustState.Paired,
                OnlineState = DeviceOnlineState.Disconnected,
                Capabilities = caps,
                PairedAtUtc = trusted.PairedAtUtc,
                LastSeenUtc = trusted.LastSeenUtc,
                CurrentSession = null
            };

            _devicesByFingerprint[trusted.Fingerprint] = device;
            count++;
        }

        _logger.Info($"DeviceManager hydrated {count} paired device(s) from TrustStore.");
    }

    public IReadOnlyCollection<TetherDevice> GetAllDevices() =>
        _devicesByFingerprint.Values.ToArray();

    public IReadOnlyCollection<TetherDevice> GetPairedDevices() =>
        _devicesByFingerprint.Values.Where(d => d.TrustState == DeviceTrustState.Paired).ToArray();

    public TetherDevice? GetByFingerprint(string fingerprint)
    {
        if (string.IsNullOrEmpty(fingerprint)) return null;
        return _devicesByFingerprint.TryGetValue(fingerprint, out var dev) ? dev : null;
    }

    public TetherDevice GetOrAddUnpairedDevice(string fingerprint, string displayName, string spkiBase64, IEnumerable<string> capabilities, string pqcPublicKeyBase64 = "")
    {
        return _devicesByFingerprint.AddOrUpdate(
            fingerprint,
            fp => new TetherDevice
            {
                DeviceId = fp,
                DisplayName = displayName,
                PublicKeySpkiBase64 = spkiBase64,
                PqcPublicKeyBase64 = pqcPublicKeyBase64,
                Fingerprint = fp,
                TrustState = DeviceTrustState.Unpaired,
                OnlineState = DeviceOnlineState.Connecting,
                Capabilities = capabilities.ToList(),
                LastSeenUtc = DateTime.UtcNow
            },
            (fp, existing) =>
            {
                // Discovery is unauthenticated. It must not mutate any metadata or key material
                // for a trusted device; only a completed, verified pairing may do that.
                if (existing.TrustState == DeviceTrustState.Paired)
                {
                    return existing;
                }

                existing.DisplayName = displayName;
                existing.PublicKeySpkiBase64 = spkiBase64;
                existing.PqcPublicKeyBase64 = pqcPublicKeyBase64;
                existing.Capabilities = capabilities.ToList();
                existing.LastSeenUtc = DateTime.UtcNow;
                return existing;
            });
    }

    public TetherDevice PromoteToPaired(string fingerprint, string displayName, string spkiBase64, IEnumerable<string> capabilities, string pqcPublicKeyBase64 = "")
    {
        // Add to TrustStore persistence
        _trustStore.AddOrUpdate(fingerprint, displayName, spkiBase64, capabilities, "3.0", pqcPublicKeyBase64);

        var device = _devicesByFingerprint.AddOrUpdate(
            fingerprint,
            fp => new TetherDevice
            {
                DeviceId = fp,
                DisplayName = displayName,
                PublicKeySpkiBase64 = spkiBase64,
                PqcPublicKeyBase64 = pqcPublicKeyBase64,
                Fingerprint = fp,
                TrustState = DeviceTrustState.Paired,
                OnlineState = DeviceOnlineState.Connected,
                Capabilities = capabilities.ToList(),
                PairedAtUtc = DateTime.UtcNow,
                LastSeenUtc = DateTime.UtcNow
            },
            (fp, existing) =>
            {
                // A device may already exist as an unpaired discovery placeholder. Promotion
                // must replace all identity material with the values authenticated by PAKE;
                // retaining placeholder keys can leave a paired device unable to reconnect.
                existing.DeviceId = string.IsNullOrWhiteSpace(existing.DeviceId) ? fp : existing.DeviceId;
                existing.DisplayName = displayName;
                existing.PublicKeySpkiBase64 = spkiBase64;
                existing.PqcPublicKeyBase64 = pqcPublicKeyBase64;
                existing.TrustState = DeviceTrustState.Paired;
                existing.OnlineState = DeviceOnlineState.Connected;
                existing.Capabilities = capabilities.ToList();
                existing.PairedAtUtc = existing.PairedAtUtc == default ? DateTime.UtcNow : existing.PairedAtUtc;
                existing.LastSeenUtc = DateTime.UtcNow;
                return existing;
            });

        _logger.Info($"DeviceManager: Device {fingerprint} ({displayName}) promoted to PAIRED.");
        return device;
    }

    /// <summary>Persists the phone's biometric-gated unlock key after identity-signed enrollment.</summary>
    public bool SetUnlockPublicKey(string fingerprint, string unlockPublicKeySpkiBase64)
    {
        if (!_trustStore.SetUnlockPublicKey(fingerprint, unlockPublicKeySpkiBase64)) return false;

        if (_devicesByFingerprint.TryGetValue(fingerprint, out var device))
        {
            device.UnlockPublicKeySpkiBase64 = unlockPublicKeySpkiBase64;
        }

        _logger.Info($"DeviceManager: unlock key enrolled for {fingerprint}.");
        return true;
    }

    public void MarkConnected(string fingerprint, TetherSession session)
    {
        if (_devicesByFingerprint.TryGetValue(fingerprint, out var device))
        {
            device.OnlineState = DeviceOnlineState.Connected;
            device.CurrentSession = session;
            device.LastSeenUtc = DateTime.UtcNow;
            _trustStore.Touch(fingerprint);
            _logger.Info($"DeviceManager: Device {fingerprint} ({device.DisplayName}) is now CONNECTED.");
        }
    }

    public bool MarkDisconnected(string fingerprint, TetherSession session)
    {
        if (_devicesByFingerprint.TryGetValue(fingerprint, out var device))
        {
            if (device.CurrentSession == session || device.CurrentSession == null)
            {
                device.OnlineState = DeviceOnlineState.Disconnected;
                device.CurrentSession = null;
                device.LastSeenUtc = DateTime.UtcNow;
                _logger.Info($"DeviceManager: Device {fingerprint} ({device.DisplayName}) is now DISCONNECTED.");
                return true;
            }
        }
        return false;
    }

    public bool RemoveDevice(string fingerprint)
    {
        bool removedFromTrust = _trustStore.Remove(fingerprint);
        bool removedFromMem = _devicesByFingerprint.TryRemove(fingerprint, out _);
        if (removedFromTrust || removedFromMem)
        {
            _logger.Info($"DeviceManager: Device {fingerprint} removed.");
            return true;
        }
        return false;
    }
}
