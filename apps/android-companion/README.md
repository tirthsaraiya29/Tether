# Tether Android Companion

The Android companion is the phone-side client for Tether's Windows and Linux host implementations. It is a Kotlin/Jetpack Compose application under active development; feature availability depends on the host platform and release.

## Current transport model

- **Control transport:** direct TCP with TLS 1.3 on port `37123`.
- **Discovery:** local mDNS/DNS-SD (`_tether._tcp`) and UDP discovery on port `37124`.
- **Pairing:** protocol version `2.0`; first-time pairing requires the J-PAKE exchange identified as `JPAKE-v1`, using a short-lived six-digit code and mutual key confirmation.
- **Identity:** Android EC P-256 identity keys are managed through Android Keystore. The current identity alias is `TetherIdentityKey_v2`; legacy v1 cleanup is retained for migration.
- **Trust:** a previously stored peer key is authoritative. Corrupt or inaccessible stored pin material fails closed; an unpinned first-contact certificate is only a TLS handshake candidate and is not trusted until the application pairing protocol completes.
- **Data plane:** file transfer and desktop streaming use their own host-side endpoints and authorization mechanisms. Do not assume they share the control listener's port or protocol.

The local network is a discovery and reachability medium, not an authentication boundary. Being on the same Wi-Fi network never grants trust.

## Network expectations

The phone and host must be able to reach one another over a supported local network. Client isolation, host firewalls, VPN routing and subnet boundaries can prevent discovery or direct connectivity. Hotspot behavior is device/network dependent; do not treat every Android hotspot topology as guaranteed.

Internet access is not required for the local control connection. Internet access may still be used for optional release/update checks and downloading releases.

## Pairing and reconnect behavior

1. The phone discovers a host using local discovery.
2. It opens the TLS 1.3 control connection.
3. The app performs the versioned handshake and checks any existing pinned host identity.
4. For a new pairing, the host creates a pending request and displays a six-digit code. The client and host complete the J-PAKE rounds and mutual key confirmation.
5. The user approves the requested capability subset. Sensitive capabilities require explicit approval.
6. The phone stores the host public key for subsequent identity-pinned connections.

An existing pin mismatch or corrupted pin store must not be bypassed by silently treating the connection as a new pairing. The user must explicitly remove/reset the old trust relationship before establishing a different identity.

## Build and test

Open `apps/android-companion` in Android Studio, or use the Gradle wrapper:

```bash
./gradlew assembleDebug
./gradlew test
./gradlew assembleRelease
```

The Android module's current Gradle configuration declares `minSdk 27`, `targetSdk 37`, and `compileSdk 37`. These values are build configuration, not a guarantee that every feature behaves identically on every device. Hardware-backed/StrongBox key support is device-dependent.

## Source map

- `app/src/main/java/com/tether/phone/MainActivity.kt`: app entry point and primary UI.
- `TetherLanService.kt`: LAN connectivity and session lifecycle.
- `TetherTransport.kt`: TLS transport and certificate/pinned-key checks.
- `TetherPairingManager.kt`: handshake and first-pairing protocol.
- `ProductionSecurityEngine.kt`: Android Keystore identity and protected pinned-key storage.
- `FileTransferClient.kt`: Android file-transfer client.

For the cross-platform protocol and trust model, see [Android connection architecture](docs/ARCHITECTURE.md). For repository-wide setup and platform status, see the [root README](../../README.md).
