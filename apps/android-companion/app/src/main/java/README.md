# Android production Kotlin source tree

## Purpose

This directory is the root of the production Kotlin source namespace for the Android companion. It contains code compiled into the applicable app variants. Its package hierarchy mirrors the app's logical architecture: the application layer coordinates host connectivity and security, while nested UI packages render user workflows.

## Package structure

- **com/** — root of the Java/Kotlin package namespace used by the app.
- **com/tether/** — Tether-owned application packages.
- **com/tether/phone/** — phone-side application implementation, including process lifecycle, discovery, transport, pairing, trust, capabilities, transfers, updates, and security.
- **com/tether/phone/ui/** — Compose presentation layer, separated into reusable components, feature screens, and theme definitions.

## Architectural boundaries

Production source is shared only where the Gradle source-set configuration says it is shared. Do not assume every file is included in every flavor. Keep bypass/debug-only behavior in its designated source set. Keep platform API usage inside the Android project and wire contracts compatible with the host implementations.

UI packages should not become the authority for peer trust or host authorization. Network, cryptographic, and persistence operations should be owned by focused application-layer components and expose state/results to Compose.

## Validation

Build normal and bypass variants and run the corresponding unit tests after shared-source changes. Use instrumentation tests for Android framework behavior and hardware-backed key guarantees. Update this README when the production package layout changes.