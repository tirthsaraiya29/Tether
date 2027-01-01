using System;
using System.Collections.Generic;
using Tether.CommunicationService.Transport;
namespace Tether.CommunicationService.Devices;
public enum DeviceTrustState
{
    Unpaired,
    PairingPending,
    Paired,
    KeyMismatch
}
public enum DeviceOnlineState
{
    Disconnected,
    Connecting,
    Connected
}
public sealed class TetherDevice
{
    public string DeviceId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PublicKeySpkiBase64 { get; set; } = "";
    public string PqcPublicKeyBase64 { get; set; } = "";
    public string UnlockPublicKeySpkiBase64 { get; set; } = "";
    public string Fingerprint { get; init; } = "";
    public DeviceTrustState TrustState { get; set; } = DeviceTrustState.Unpaired;
    public DeviceOnlineState OnlineState { get; set; } = DeviceOnlineState.Disconnected;
    public List<string> Capabilities { get; set; } = new();
    public DateTime PairedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public TetherSession? CurrentSession { get; set; }
}
