using System;
using System.Collections.Generic;

namespace Tether.Shared.Authorization;

public interface ITrustedDeviceRecord
{
    string DeviceId { get; }
    string DisplayName { get; }
    string PublicKeySpkiBase64 { get; }
    string PqcPublicKeyBase64 { get; }
    string UnlockPublicKeySpkiBase64 { get; }
    string Fingerprint { get; }
    DateTime PairedAtUtc { get; }
    DateTime LastSeenUtc { get; }
    List<string> Capabilities { get; }
    string ProtocolVersion { get; }
    int CapabilityConsentVersion { get; }
}
