# Tether Wire Protocol Specification

Canonical contract shared by the Windows service (`Tether.CommunicationService`),
Linux daemon (`Tether.LinuxDaemon`), and Android companion (`apps/android-companion`).
Desktop hosts consume the authoritative C# definitions in `shared/Tether.Shared`.

## Ports and transports

| Port | Transport | Purpose |
| --- | --- | --- |
| 37123 | TCP (TLS 1.3) | Control plane: handshake, PAKE pairing, commands, telemetry |
| 37124 | TCP (TLS 1.3) | Authenticated HTTP file transfer |
| 37124 | UDP | LAN discovery probe and response |
| 5353 | UDP (multicast) | mDNS service advertisement (`_tether._tcp.`) |

Port 37124 carries both UDP discovery and TCP file transfer; the transport
protocol disambiguates traffic.

## Protocol version

Authoritative version: `3.0` (`Tether.Shared.Protocol.ProtocolVersion.Current`).
Inbound handshakes advertising any other version (including legacy `2.0`) are
rejected. See [VERSIONING.md](VERSIONING.md) for details.

## Phase 0 drift resolution table

Audited against Android companion (`TetherPairingManager.kt`, `TetherLanService.kt`),
Windows (`Tether.CommunicationService`), and Linux (`Tether.LinuxDaemon`).

| Message | Field | Windows (before) | Linux (before) | Android (actual) | Canonical resolution |
| --- | --- | --- | --- | --- | --- |
| `HANDSHAKE_INIT` | `capabilityVersion` | missing | present (`int = 1`) | sends `TetherCapability.MODEL_VERSION` | Include optional `capabilityVersion` (`int`, default `1`) |
| `HANDSHAKE_RESPONSE` | `capabilityVersion` | missing | present (`TetherCapabilities.ModelVersion`) | optional | Include `capabilityVersion` (default `TetherCapabilities.ModelVersion`) |
| `HANDSHAKE_RESPONSE` | `os` | missing | present (`"linux"`) | optional | Include `os` (`string?`, platform-supplied: `"windows"` or `"linux"`) |
| `HANDSHAKE_RESPONSE` | `buildProfile` | missing | present (`BuildProfile.Name`) | optional | Include `buildProfile` (`string?`, platform-supplied) |
| `HANDSHAKE_RESPONSE` | `version` | `"3.0"` (while `TetherSession` held `"2.0"`) | `"3.0"` | expects `"3.0"` | Use `ProtocolVersion.Current` (`"3.0"`) everywhere |
| `COMMAND_EXECUTE` | `unlockChallenge`, `unlockProof`, `pqcUnlockProof` | present | missing | sends all three for unlock | Include in canonical model (default `""`) |
| `CONFIRM_COMMAND` | `requestId`, `success`, `reason`, `errorCode`, `state`, `volumeLevel`, `isMuted`, `brightnessLevel` | missing | present | reads all fields | Include superset in canonical model |

## Directory layout

- [VERSIONING.md](VERSIONING.md): version rules and negotiation policy
- [discovery/](discovery/): UDP probe and mDNS advertisement contracts
- [pairing/](pairing/): J-PAKE pairing flow and key derivation
- [messages/](messages/): canonical JSON frame schemas
- [security/](security/): TLS 1.3, PQC transcript, replay protection, proofs
- [transport/](transport/): length-prefixed framing and connection limits
- [capabilities/](capabilities/): capability tokens and authorization rules
- [test-vectors/](test-vectors/): shared framing, serialization, and PAKE vectors
