using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Tether.LinuxDaemon.Trust;
using Tether.Shared.Logging;

namespace Tether.LinuxDaemon.Devices;

public sealed class LinuxDeviceManager
{
    private readonly ITetherLogger _logger;
    private readonly LinuxTrustStore _trustStore;
    private readonly ConcurrentDictionary<string, LinuxDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _activeSessionByDevice = new(StringComparer.OrdinalIgnoreCase);

    public LinuxDeviceManager(ITetherLogger logger, LinuxTrustStore trustStore)
    {
        _logger = logger;
        _trustStore = trustStore;
        ReloadFromTrustStore();
    }

    /// <summary>
    /// Reconciles the in-memory device map in place with the trust store. Existing
    /// LinuxDevice instances are updated rather than replaced so live LinuxSession.Device
    /// references never become stale after pairing, revoke, or capability changes.
    /// </summary>
    public void ReloadFromTrustStore()
    {
        var records = _trustStore.All();
        var liveFingerprints = new HashSet<string>(records.Select(r => r.Fingerprint), StringComparer.OrdinalIgnoreCase);

        foreach (var record in records)
        {
            if (_devices.TryGetValue(record.Fingerprint, out var existing))
            {
                existing.DisplayName = record.DisplayName;
                existing.UnlockPublicKeySpkiBase64 = record.UnlockPublicKeySpkiBase64;
                existing.ProtocolVersion = record.ProtocolVersion;
                existing.LastSeenUtc = record.LastSeenUtc;
                existing.UpdateCapabilities(record.Capabilities);
            }
            else
            {
                _devices[record.Fingerprint] = LinuxDevice.FromRecord(record);
            }
        }

        foreach (string fingerprint in _devices.Keys.ToArray())
        {
            if (liveFingerprints.Contains(fingerprint)) continue;
            if (_devices.TryRemove(fingerprint, out var removed))
            {
                removed.UpdateCapabilities(Array.Empty<string>());
                removed.IsConnected = false;
                _activeSessionByDevice.TryRemove(fingerprint, out _);
            }
        }
    }

    public bool IsDevicePaired(string fingerprint)
    {
        return _trustStore.FindByFingerprint(fingerprint) != null;
    }

    public LinuxDevice? GetDevice(string fingerprint)
    {
        if (_devices.TryGetValue(fingerprint, out var dev)) return dev;
        var record = _trustStore.FindByFingerprint(fingerprint);
        if (record != null)
        {
            dev = LinuxDevice.FromRecord(record);
            _devices[fingerprint] = dev;
            return dev;
        }
        return null;
    }

    public void MarkConnected(string fingerprint, string? sessionId = null)
    {
        var dev = GetDevice(fingerprint);
        if (dev != null)
        {
            if (!string.IsNullOrEmpty(sessionId))
                _activeSessionByDevice[fingerprint] = sessionId;
            dev.IsConnected = true;
            dev.LastSeenUtc = DateTime.UtcNow;
            _trustStore.Touch(fingerprint);
        }
    }

    public void MarkDisconnected(string fingerprint, string? sessionId = null)
    {
        if (!string.IsNullOrEmpty(sessionId) &&
            _activeSessionByDevice.TryGetValue(fingerprint, out string? activeSession) &&
            !string.Equals(activeSession, sessionId, StringComparison.OrdinalIgnoreCase))
        {
            // A newer session for this device is already active; do not mark it offline.
            return;
        }
        _activeSessionByDevice.TryRemove(fingerprint, out _);
        if (_devices.TryGetValue(fingerprint, out var dev))
        {
            dev.IsConnected = false;
            dev.LastSeenUtc = DateTime.UtcNow;
            _trustStore.Touch(fingerprint);
        }
    }

    public IReadOnlyCollection<LinuxDevice> AllDevices() => _devices.Values.ToList();

    public bool UpdateDeviceCapabilities(string fingerprint, IEnumerable<string> newCapabilities)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return false;
        if (!_trustStore.UpdateCapabilities(fingerprint, newCapabilities))
            return false;

        var updatedRecord = _trustStore.FindByFingerprint(fingerprint);
        if (updatedRecord != null && _devices.TryGetValue(fingerprint, out var liveDevice))
        {
            liveDevice.UpdateCapabilities(updatedRecord.Capabilities);
        }
        return true;
    }
}
