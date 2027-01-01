using System.Text.Json.Serialization;
using Tether.Shared.Pairing;
using Tether.Shared.Security;

namespace Tether.Shared.Protocol;

public static class HandshakeStatus
{
    public const string Paired = "PAIRED";
    public const string PairingPending = "PAIRING_PENDING";
    public const string PairingAccepted = "PAIRING_ACCEPTED";
    public const string PairingDenied = "PAIRING_DENIED";
    public const string Unpaired = "UNPAIRED";
}

public sealed record HandshakeInit
{
    [JsonPropertyName("type")] public string Type { get; init; } = "HANDSHAKE_INIT";
    [JsonPropertyName("version")] public string Version { get; init; } = "";
    [JsonPropertyName("deviceId")] public string DeviceId { get; init; } = "";
    [JsonPropertyName("deviceName")] public string DeviceName { get; init; } = "";
    [JsonPropertyName("publicKey")] public string PublicKey { get; init; } = "";
    [JsonPropertyName("pqcPublicKey")] public string PqcPublicKey { get; init; } = "";
    [JsonPropertyName("nonce")] public string Nonce { get; init; } = "";
    [JsonPropertyName("isPairingRequested")] public bool IsPairingRequested { get; init; }
    [JsonPropertyName("capabilities")] public string Capabilities { get; init; } = "";
    [JsonPropertyName("capabilityVersion")] public int CapabilityVersion { get; init; } = 1;
    [JsonPropertyName("pake")] public string Pake { get; init; } = "";
    [JsonPropertyName("hybridX25519Pub")] public string HybridX25519Pub { get; init; } = "";
    [JsonPropertyName("hybridMlKem1024Pub")] public string HybridMlKem1024Pub { get; init; } = "";
}

public sealed record HandshakeResponse
{
    [JsonPropertyName("type")] public string Type { get; init; } = "HANDSHAKE_RESPONSE";
    [JsonPropertyName("version")] public string Version { get; init; } = ProtocolVersion.Current;
    [JsonPropertyName("deviceId")] public string DeviceId { get; init; } = "";
    [JsonPropertyName("deviceName")] public string DeviceName { get; init; } = "";
    [JsonPropertyName("publicKey")] public string PublicKey { get; init; } = "";
    [JsonPropertyName("pqcPublicKey")] public string PqcPublicKey { get; init; } = "";
    [JsonPropertyName("pqcSignature")] public string PqcSignature { get; init; } = "";
    [JsonPropertyName("status")] public string Status { get; init; } = HandshakeStatus.Unpaired;
    [JsonPropertyName("capabilities")] public string Capabilities { get; init; } = "";
    [JsonPropertyName("capabilityVersion")] public int CapabilityVersion { get; init; } = TetherCapabilities.ModelVersion;
    [JsonPropertyName("pqc")] public bool Pqc { get; init; }
    [JsonPropertyName("hybridX25519Pub")] public string? HybridX25519Pub { get; init; }
    [JsonPropertyName("hybridMlKem1024Ct")] public string? HybridMlKem1024Ct { get; init; }
    [JsonPropertyName("os")] public string? Os { get; init; }
    [JsonPropertyName("requestId")] public string? RequestId { get; init; }
    [JsonPropertyName("commitment")] public string? Commitment { get; init; }
    [JsonPropertyName("serverNonce")] public string? ServerNonce { get; init; }
    [JsonPropertyName("pairingProtocol")] public string PairingProtocol { get; init; } = "";
    [JsonPropertyName("reason")] public string Reason { get; init; } = "";
    [JsonPropertyName("buildProfile")] public string? BuildProfile { get; init; }
    [JsonPropertyName("pakeRound1")] public PakeRound1Wire? PakeRound1 { get; init; }
}

public sealed record CommandExecute
{
    [JsonPropertyName("type")] public string Type { get; init; } = "COMMAND_EXECUTE";
    [JsonPropertyName("requestId")] public string RequestId { get; init; } = "";
    [JsonPropertyName("command")] public string Command { get; init; } = "";
    [JsonPropertyName("timestamp")] public long Timestamp { get; init; }
    [JsonPropertyName("unlockChallenge")] public string UnlockChallenge { get; init; } = "";
    [JsonPropertyName("unlockProof")] public string UnlockProof { get; init; } = "";
    [JsonPropertyName("pqcUnlockProof")] public string PqcUnlockProof { get; init; } = "";
}

public sealed record ConfirmCommand
{
    [JsonPropertyName("type")] public string Type { get; init; } = "CONFIRM_COMMAND";
    [JsonPropertyName("requestId")] public string RequestId { get; init; } = "";
    [JsonPropertyName("confirmedCommand")] public string ConfirmedCommand { get; init; } = "";
    [JsonPropertyName("success")] public bool Success { get; init; }
    [JsonPropertyName("reason")] public string Reason { get; init; } = "OK";
    [JsonPropertyName("errorCode")] public string? ErrorCode { get; init; }
    [JsonPropertyName("state")] public string? State { get; init; }
    [JsonPropertyName("volumeLevel")] public int VolumeLevel { get; init; } = -1;
    [JsonPropertyName("isMuted")] public bool IsMuted { get; init; }
    [JsonPropertyName("brightnessLevel")] public int BrightnessLevel { get; init; } = -1;
}

public sealed record LaptopStateFrame
{
    [JsonPropertyName("type")] public string Type { get; init; } = "LAPTOP_STATE";
    [JsonPropertyName("batteryLevel")] public int BatteryLevel { get; init; } = -1;
    [JsonPropertyName("batteryPercent")] public int BatteryPercent { get; init; } = -1;
    [JsonPropertyName("isCharging")] public bool IsCharging { get; init; }
    [JsonPropertyName("lockState")] public string LockState { get; init; } = "UNKNOWN";
    [JsonPropertyName("wallpaperB64")] public string? WallpaperB64 { get; init; }
    [JsonPropertyName("wallpaperHash")] public string? WallpaperHash { get; init; }
    [JsonPropertyName("volumeLevel")] public int VolumeLevel { get; init; } = -1;
    [JsonPropertyName("isMuted")] public bool IsMuted { get; init; }
    [JsonPropertyName("brightnessLevel")] public int BrightnessLevel { get; init; } = -1;
    [JsonPropertyName("timestamp")] public long Timestamp { get; init; }
}
