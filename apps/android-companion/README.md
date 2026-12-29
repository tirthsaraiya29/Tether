# Tether Android Companion

The Android companion is the phone-side client for Tether's Windows and Linux host implementations. It is a Kotlin/Jetpack Compose application under active development; feature availability depends on the host platform and release.

## Current transport model

- **Control transport:** direct TCP with TLS 1.3 on port `37123`.
- **Discovery:** local mDNS/DNS-SD (`_tether._tcp`) and UDP discovery on port `37124`.
- **Pairing:** protocol version `3.0`; first-time pairing requires the J-PAKE exchange identified as `JPAKE-v1`, using a short-lived six-digit code and mutual key confirmation.
- **Identity:** Android EC P-256 identity keys are managed through Android Keystore. The current identity alias is `TetherIdentityKey_v3`; the v2.0.0 migration replaces the previous identity, unlock and storage aliases and clears previous pinned-host state.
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
./gradlew :app:assembleNormalDebug
./gradlew :app:testNormalDebugUnitTest :app:testBypassDebugUnitTest
```

### Signed release builds

Every release variant (normal and developer-bypass) must be signed with the configured release keystore. The expected APK signing public-key pin is derived directly from that same keystore during Gradle configuration; there is no hard-coded fallback. A release build fails before compilation if the keystore, store password, alias, or key password is missing or invalid.

Provide these values to Gradle as environment variables or Gradle properties:

- `TETHER_RELEASE_STORE_FILE`
- `TETHER_RELEASE_STORE_PASSWORD`
- `TETHER_RELEASE_KEY_ALIAS`
- `TETHER_RELEASE_KEY_PASSWORD`

For local Android Studio builds, you can place the four properties in your user-level Gradle properties file (on Windows: `%USERPROFILE%\.gradle\gradle.properties`; on macOS/Linux: `~/.gradle/gradle.properties`). Keep this file outside the repository and never commit keystore credentials. The Android Studio **Generate Signed Bundle / APK** wizard's keystore fields do not, by themselves, configure the Gradle properties used to derive the embedded signer pin. Configure the same keystore values for Gradle before generating a release APK.

Then run `./gradlew assembleNormalRelease` or `./gradlew assembleBypassRelease` (use `gradlew.bat` on Windows).

The Android module's current Gradle configuration declares `minSdk 28`, `targetSdk 37`, and `compileSdk 37`. StrongBox is a hard requirement for identity, unlock, and storage keys; devices without usable StrongBox support cannot use Tether.

## Source map

- `app/src/main/java/com/tether/phone/MainActivity.kt`: app entry point and primary UI.
- `TetherLanService.kt`: LAN connectivity and session lifecycle.
- `TetherTransport.kt`: TLS transport and certificate/pinned-key checks.
- `TetherPairingManager.kt`: handshake and first-pairing protocol.
- `ProductionSecurityEngine.kt`: Android Keystore identity and protected pinned-key storage.
- `FileTransferClient.kt`: Android file-transfer client.

For the cross-platform protocol and trust model, see [Android connection architecture](docs/ARCHITECTURE.md). For repository-wide setup and platform status, see the [root README](../../README.md).


## Directory file inventory

- **`.gitignore`**: Supporting file for this directory's android companion application subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.
- **`build.gradle.kts`**: Supporting file for this directory's android companion application subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.
- **`gradle.properties`**: Configuration consumed by the associated build, runtime, installer or hosting tool. It supplies settings and packaging/deployment behavior; changes can affect reproducibility, runtime defaults or installation outcomes.
- **`gradlew`**: Supporting file for this directory's android companion application subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.
- **`gradlew.bat`**: Implementation of the gradlew responsibility within android companion application. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.
- **`settings.gradle.kts`**: Supporting file for this directory's android companion application subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.

## Build inputs and impact

- Root Gradle settings and the version catalog select the Android build and dependency graph.
- The app module build file defines variants, signing, SDK levels and packaging rules.
- Wrapper files pin the Gradle launcher; update them only with an intentional Gradle upgrade.
- Application code can affect pairing, trust, device capabilities, updates and remote-control flows. Variant resources affect only APK variants that include the corresponding source set.
- Keep signing material outside the repository. Release builds must use the configured release keystore and must not fall back to a development identity.
