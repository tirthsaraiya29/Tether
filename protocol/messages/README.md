# Canonical Messages

Authoritative C# definitions live in `shared/Tether.Shared/Protocol/TetherMessages.cs`.
JSON serialization uses camelCase property naming and case-insensitive deserialization (`FrameCodec.JsonOptions`).

## `HANDSHAKE_INIT`

- `type`: `"HANDSHAKE_INIT"`
- `version`: must equal `"3.0"`
- `deviceId`, `deviceName`: client identity metadata
- `publicKey`: base64 SPKI DER
- `pqcPublicKey`: base64 ML-DSA-87 public key
- `nonce`: base64 32-byte client nonce
- `isPairingRequested`: boolean
- `capabilities`: comma-separated capability list
- `capabilityVersion`: int (default `1`)
- `pake`: `"JPAKE-v1"` when pairing
- `hybridX25519Pub`, `hybridMlKem1024Pub`: mandatory hybrid KEM public keys

## `HANDSHAKE_RESPONSE`

- `type`: `"HANDSHAKE_RESPONSE"`
- `version`: `"3.0"`
- `status`: `PAIRED`, `PAIRING_PENDING`, `PAIRING_ACCEPTED`, `PAIRING_DENIED`, or `UNPAIRED`
- `capabilityVersion`: `TetherCapabilities.ModelVersion`
- `os`: `"windows"` or `"linux"`
- `buildProfile`: host build profile (e.g. `"production"`, `"dev"`)
- `pqc`, `pqcPublicKey`, `pqcSignature`, `hybridX25519Pub`, `hybridMlKem1024Ct`
- `requestId`, `commitment`, `serverNonce`, `pairingProtocol`, `reason`, `pakeRound1`

## `COMMAND_EXECUTE`

- `type`: `"COMMAND_EXECUTE"`
- `requestId`, `command`, `timestamp`
- `unlockChallenge`, `unlockProof`, `pqcUnlockProof` (empty string when not an unlock command)

## `CONFIRM_COMMAND`

- `type`: `"CONFIRM_COMMAND"`
- `requestId`, `confirmedCommand`, `success`, `reason`, `errorCode`, `state`
- `volumeLevel`, `isMuted`, `brightnessLevel`

## `LAPTOP_STATE`

- `type`: `"LAPTOP_STATE"`
- `batteryLevel`, `batteryPercent`, `isCharging`, `lockState`
- `wallpaperB64`, `wallpaperHash`, `volumeLevel`, `isMuted`, `brightnessLevel`, `timestamp`
