using System;
using System.Collections.Generic;
using Tether.LinuxDaemon.Trust;

namespace Tether.LinuxDaemon.Devices;

public sealed class LinuxDevice
{
    public string DeviceId { get; init; } = "";
    public string DisplayName { get; set; } = "";
    public string Fingerprint { get; init; } = "";
    public string PublicKeySpkiBase64 { get; init; } = "";
    public string UnlockPublicKeySpkiBase64 { get; set; } = "";
    public List<string> Capabilities { get; set; } = new();
    public string ProtocolVersion { get; set; } = "2.0";
    public DateTime PairedAtUtc { get; init; }
    public DateTime LastSeenUtc { get; set; }
    public bool IsConnected { get; set; }

    public static LinuxDevice FromRecord(TrustedPhoneRecord r)
    {
        var caps = new List<string>(r.Capabilities);
        // LOCK is a narrow capability. It must never imply POWER_ELEVATED (unlock,
        // shutdown, reboot, and other privileged operations); older trust records that
        // only granted LOCK retain exactly that permission.
        // Trust stores written before the admin capability existed still need admin parity with Windows.
        if (!caps.Contains("LINUX_ADMIN", StringComparer.OrdinalIgnoreCase) && !caps.Contains("ADMIN", StringComparer.OrdinalIgnoreCase))
        {
            caps.Add("LINUX_ADMIN");
        }

        return new()
        {
            DeviceId = r.DeviceId,
            DisplayName = r.DisplayName,
            Fingerprint = r.Fingerprint,
            PublicKeySpkiBase64 = r.PublicKeySpkiBase64,
            UnlockPublicKeySpkiBase64 = r.UnlockPublicKeySpkiBase64,
            Capabilities = caps,
            ProtocolVersion = r.ProtocolVersion,
            PairedAtUtc = r.PairedAtUtc,
            LastSeenUtc = r.LastSeenUtc,
            IsConnected = false
        };
    }
}
