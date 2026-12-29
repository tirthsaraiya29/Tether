# Android application module

## Purpose

Installable app build configuration, production sources, variant resources and tests. Gradle variants produce normal/bypass debug and release APKs.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `AppSignaturePinTest.kt`

Automated test coverage for app signature pin. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `CompanionCapabilityTests.kt`

Automated test coverage for companion capability. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `HybridSessionCipherTest.kt`

Automated test coverage for hybrid session cipher. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `IntegrityReportTest.kt`

Automated test coverage for integrity report. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `IntegrityUnlockAttemptGuardTest.kt`

Automated test coverage for integrity unlock attempt guard. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `MlDsa87IdentityTest.kt`

Automated test coverage for ml dsa87identity. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `PairingCommitAndProtocolTests.kt`

Automated test coverage for pairing commit and protocol. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `PqcHandshakeTranscriptTest.kt`

Automated test coverage for pqc handshake transcript. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `ProductionSecurityEngineTest.kt`

Automated test coverage for production security engine. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TetherHotspotDiscoveryTest.kt`

Automated test coverage for tether hotspot discovery. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `TetherTransportTrustManagerTest.kt`

Automated test coverage for tether transport trust manager. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

### `UpdateCheckerTest.kt`

Automated test coverage for update checker. It arranges controlled inputs, exercises the relevant contract and checks expected outcomes; it depends on the test framework and implementation under test, and protects this subsystem against regressions.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
