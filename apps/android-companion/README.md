# Tether Android companion

## Product role

The Android companion is Tether's phone-side application. It discovers Windows and Linux hosts on the local network, establishes protected connections, performs first-time pairing, stores host identity pins, and presents the controls available to the paired device. It is a client of the host implementations, not a privileged host component.

## Core responsibilities

The app coordinates discovery, TLS transport, pairing, trust persistence, capability negotiation, host-state display, remote input, desktop viewing, terminal access, file transfer, notification synchronization, and update workflows. Each feature is implemented in the app module and organized under the phone package. Compose screens should render state from the application layer rather than implementing their own network or cryptographic logic.

## Security model

Discovery locates a candidate host but does not authenticate it. TLS protects the control connection, while the versioned pairing exchange and stored identity pin establish peer trust. A pin mismatch or corrupt trust store must not silently become a fresh pairing. Pairing does not automatically grant every capability; the host must enforce each sensitive operation independently.

Android identity and unlock keys are managed through Android Keystore and the configured hardware-backed requirements. Release signing and the expected signer pin must come from the same configured keystore. Do not commit signing material or add a software fallback that weakens the release security contract.

## Build and validation

The app module contains normal and bypass flavors, debug-specific source sets, JVM tests, and instrumentation tests. Use the Gradle wrapper and build the affected variants after changing shared sources. For protocol, identity, pairing, or trust changes, validate against both Windows and Linux hosts. For hardware-backed key behavior, test on supported physical hardware rather than treating an emulator as proof.

See the child README files for module, source-set, UI, and resource details. Keep this overview synchronized with current SDK levels, protocol version, signing requirements, and platform support.