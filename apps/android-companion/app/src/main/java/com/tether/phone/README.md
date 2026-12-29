# Android companion application core

## Purpose

This package contains the Android-side implementation of Tether's phone client. It coordinates host discovery, protected transport, pairing, device trust, capability requests, file transfer, remote input, desktop streaming, update handling, and the state presented by the Compose UI. It is the Android counterpart to the Windows CommunicationService and Linux daemon, so protocol and identity behavior must remain compatible across all three implementations.

## Main implementation areas

- **Application entry and lifecycle** — MainActivity and TetherApplication establish the Android process and UI lifecycle. Keep initialization safe across process recreation and avoid treating activity lifetime as network-session lifetime.
- **Discovery and connectivity** — TetherDiscoveryManager and TetherLanService find hosts and coordinate connection/session lifecycle. Discovery is not authentication; local network reachability must never establish trust.
- **Transport and pairing** — TetherTransport owns the TLS control connection and host identity checks. TetherPairingManager implements first-time pairing and mutual key confirmation. Existing pins remain authoritative; a mismatch must not silently become a new pairing.
- **Identity and security** — ProductionSecurityEngine, AndroidKeyAttestation, MlDsa87Identity, HybridKemTransport, and related security models manage device identity, attestation, cryptographic protocol support, and protected key material. StrongBox-backed key requirements and release signer pinning are security contracts, not optional performance settings.
- **Host state and capabilities** — laptop state models/cache, capability management, remote input, and notification listeners translate host state and supported operations into app-facing models.
- **Transfers and updates** — FileTransferClient and its notification manager own transfer coordination; UpdateChecker, UpdateCheckService, InAppUpdateInstaller, and related UI/receiver classes own update discovery and installation lifecycle.
- **Power and unlock flows** — pairing confirmation, unlock receivers/notifiers, power-event handling, and integrity guards support security-sensitive workflows. Preserve explicit user intent and host-side authorization.

## Architecture rules

Keep UI state separate from cryptographic state. Do not store private key material or authentication proofs in ordinary preferences. Do not treat a successful TLS handshake as proof that a host is paired. Keep capability grants distinct from peer trust. Avoid long-running work in Activity callbacks and make services/receivers resilient to process death and duplicate delivery.

Changes to protocol fields, identity aliases, key algorithms, signing pins, or update trust must be coordinated with the Windows and Linux implementations and release tooling.

## Validation

Run the Android unit tests and assemble the normal and bypass variants. Test pairing and reconnect with clean and existing trust stores, mismatch and corrupt-store failures, permission revocation, process recreation, background/foreground transitions, interrupted transfers, update failures, and host disconnect. For cryptographic changes, add negative tests and obtain independent review.