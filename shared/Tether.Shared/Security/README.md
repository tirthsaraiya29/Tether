# Shared security primitives

## Purpose

Cryptographic, identity, attestation, capability, proof, TPM and trust-validation components used across host services.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `AndroidAttestationVerifier.cs`

Implementation of the android attestation verifier responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `AuthenticodeVerifier.cs`

Implementation of the authenticode verifier responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `FallbackCredentialStore.cs`

Implementation of the fallback credential store responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `FallbackCredentialValidator.cs`

Implementation of the fallback credential validator responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `FileTransferRequestProof.cs`

Implementation of the file transfer request proof responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `HybridKemTransport.cs`

Hybrid key-establishment and session-protection implementation combining X25519 with ML-KEM and deriving directional frame keys; it affects confidentiality and protocol interoperability.

### `IHostIdentity.cs`

Implementation of the ihost identity responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `LocalUiTokenFile.cs`

Implementation of the local ui token file responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `MlDsa65ManifestSignature.cs`

Implementation of the ml dsa65manifest signature responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `MlDsa87Signature.cs`

Implementation of the ml dsa87signature responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `PairingThrottleStore.cs`

Implementation of the pairing throttle store responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `PqcHandshakeTranscript.cs`

Implementation of the pqc handshake transcript responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `ProcessImageTrust.cs`

Implementation of the process image trust responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TetherCapabilities.cs`

Implementation of the tether capabilities responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TlsClientCertificateBinding.cs`

Implementation of the tls client certificate binding responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Tpm2LinuxSealer.cs`

Implementation of the tpm2linux sealer responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `WindowsTpmCng.cs`

Implementation of the windows tpm cng responsibility within shared security primitives. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
