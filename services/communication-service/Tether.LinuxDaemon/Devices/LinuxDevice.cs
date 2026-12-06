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
    public string PqcPublicKeyBase64 { get; init; } = "";
    public string UnlockPublicKeySpkiBase64 { get; set; } = "";
    public List<string> Capabilities { get; set; } = new();
    public string ProtocolVersion { get; set; } = "3.0";
    public DateTime PairedAtUtc { get; init; }
    public DateTime LastSeenUtc { get; set; }
    public bool IsConnected { get; set; }

    public static LinuxDevice FromRecord(TrustedPhoneRecord r)
    {
        // Preserve only capabilities explicitly stored in the trust record. Never infer
        // LINUX_ADMIN from a missing/legacy capability field: that silently escalates every
        // historical paired device to administrator access. LOCK remains a narrow permission. 
        var caps = new List<string>(r.Capabilities ?? new List<string>());

        return new()
        {
            DeviceId = r.DeviceId,
            DisplayName = r.DisplayName,
            Fingerprint = r.Fingerprint,
            PublicKeySpkiBase64 = r.PublicKeySpkiBase64,
            PqcPublicKeyBase64 = r.PqcPublicKeyBase64,
            UnlockPublicKeySpkiBase64 = r.UnlockPublicKeySpkiBase64,
            Capabilities = caps,
            ProtocolVersion = r.ProtocolVersion,
            PairedAtUtc = r.PairedAtUtc,
            LastSeenUtc = r.LastSeenUtc,
            IsConnected = false
        };
    }
}
