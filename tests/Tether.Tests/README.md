# Repository directory

## Purpose

Supporting files for this directory's subsystem.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `ApplicationManagerTests.cs`

Automated test coverage for application manager. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `AuthenticodeVerifierTests.cs`

Automated test coverage for authenticode verifier. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `EventBusConcurrencyTests.cs`

Automated test coverage for event bus concurrency. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `FallbackAuthenticationTests.cs`

Automated test coverage for fallback authentication. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `FallbackCredentialTestProtector.cs`

Implementation of the fallback credential test protector responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `GlobalNamedEventTests.cs`

Automated test coverage for global named event. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `HandshakeDeviceIdValidationTests.cs`

Automated test coverage for handshake device id validation. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `MlDsa65ManifestSignatureTests.cs`

Automated test coverage for ml dsa65manifest signature. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `MlDsa87SignatureTests.cs`

Automated test coverage for ml dsa87signature. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `PqcHandshakeTranscriptTests.cs`

Automated test coverage for pqc handshake transcript. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `SafeCredentialProviderRestorationTests.cs`

Automated test coverage for safe credential provider restoration. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_POT_001_TrustStoreSecurityTests.cs`

Automated test coverage for teth pot 001 trust store security. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_REG_001_WorkflowRejectionTests.cs`

Automated test coverage for teth reg 001 workflow rejection. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_001_FilesCapabilityTests.cs`

Automated test coverage for teth sec 001 files capability. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_003_ConsoleSessionIpcTests.cs`

Automated test coverage for teth sec 003 console session ipc. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_004_BoundedPayloadTests.cs`

Automated test coverage for teth sec 004 bounded payload. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_005_FilesystemAndDeviceBindingTests.cs`

Automated test coverage for teth sec 005 filesystem and device binding. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_006_CryptoVaultAndGeneralHardeningTests.cs`

Automated test coverage for teth sec 006 crypto vault and general hardening. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_007_UnlockAuthorizationTests.cs`

Automated test coverage for teth sec 007 unlock authorization. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_008_ReplayGuardTests.cs`

Automated test coverage for teth sec 008 replay guard. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_009_HardeningTests.cs`

Automated test coverage for teth sec 009 hardening. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_010_EndpointAuthorizationTests.cs`

Automated test coverage for teth sec 010 endpoint authorization. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_011_PairingThrottleTests.cs`

Automated test coverage for teth sec 011 pairing throttle. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_012_ReplayCapacityTests.cs`

Automated test coverage for teth sec 012 replay capacity. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_013_LocalUiTokenStorageTests.cs`

Automated test coverage for teth sec 013 local ui token storage. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_014_PipeIdentityAndAclTests.cs`

Automated test coverage for teth sec 014 pipe identity and acl. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_015_BiometricUnlockEnrollmentTests.cs`

Automated test coverage for teth sec 015 biometric unlock enrollment. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_016_PakePairingTests.cs`

Automated test coverage for teth sec 016 pake pairing. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_017_HttpProofOrderingTests.cs`

Automated test coverage for teth sec 017 http proof ordering. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_018_VaultRegistryAclTests.cs`

Automated test coverage for teth sec 018 vault registry acl. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TETH_SEC_019_HardeningAndAttestationTests.cs`

Automated test coverage for teth sec 019 hardening and attestation. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TerminalTests.cs`

Automated test coverage for terminal. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TestHelpers.cs`

Implementation of the test helpers responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Tether.Tests.csproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

### `UdpDiscoveryHotspotTests.cs`

Automated test coverage for udp discovery hotspot. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `Win32InputAbiTests.cs`

Automated test coverage for win32input abi. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
