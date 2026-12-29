# Linux daemon tests

## Purpose

Tests discovery, pairing, trust, authorization, PAM, input, terminal, file transfer, desktop and daemon lifecycle behavior.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `DiscoveryTests.cs`

Automated test coverage for discovery. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `FileTransferTests.cs`

Automated test coverage for file transfer. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `FrameCodecTests.cs`

Automated test coverage for frame codec. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `FreshPairingMigrationTests.cs`

Automated test coverage for fresh pairing migration. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `HybridKemTests.cs`

Automated test coverage for hybrid kem. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `InProcessDaemonIntegrationTests.cs`

Automated test coverage for in process daemon integration. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxAdminManagerTests.cs`

Automated test coverage for linux admin manager. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxCapabilityContractTests.cs`

Automated test coverage for linux capability contract. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxConcurrencyAndLifecycleTests.cs`

Automated test coverage for linux concurrency and lifecycle. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxDevProdProfileTests.cs`

Automated test coverage for linux dev prod profile. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxFileTransferAuthorizationTests.cs`

Automated test coverage for linux file transfer authorization. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxFileTransferHttpTests.cs`

Automated test coverage for linux file transfer http. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxForensicRemediationTests.cs`

Automated test coverage for linux forensic remediation. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxHardwareExecutorTests.cs`

Automated test coverage for linux hardware executor. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxIdentityTests.cs`

Automated test coverage for linux identity. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxInputTests.cs`

Automated test coverage for linux input. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxMediaAndAppTests.cs`

Automated test coverage for linux media and app. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPacketRouterAuthorizationTests.cs`

Automated test coverage for linux packet router authorization. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPairingAndSessionTests.cs`

Automated test coverage for linux pairing and session. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPairingCommitAndAttestationTests.cs`

Automated test coverage for linux pairing commit and attestation. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPairingConsentTests.cs`

Automated test coverage for linux pairing consent. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPairingStressAndRegressionTests.cs`

Automated test coverage for linux pairing stress and regression. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxPamAuthServerTests.cs`

Automated test coverage for linux pam auth server. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxRemoteDesktopTests.cs`

Automated test coverage for linux remote desktop. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxSecurityHardeningTests.cs`

Automated test coverage for linux security hardening. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxTerminalTests.cs`

Automated test coverage for linux terminal. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxTrustStoreTests.cs`

Automated test coverage for linux trust store. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LinuxUnlockAuthorizationServiceTests.cs`

Automated test coverage for linux unlock authorization service. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `LiveDaemonIntegrationTests.cs`

Automated test coverage for live daemon integration. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `PlatformDetectionTests.cs`

Automated test coverage for platform detection. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `Tether.LinuxTests.csproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
