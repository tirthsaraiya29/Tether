# Android main production source set

## Purpose

The main source set contains the common production Android manifest, Kotlin implementation, and resources used by the app's applicable normal and bypass variants. It is the shared production baseline; flavor- or build-type-specific additions belong in their dedicated source sets.

## File guide

- **AndroidManifest.xml** — declares the app's Android components, permissions, services, receivers, intent filters, and platform configuration. Exported components and permission changes are security-sensitive.
- **ic_launcher-playstore.png** — store/listing artwork for the Android application. It affects branding and distribution presentation, not application logic.
- **java/** — production Kotlin/Java source namespace. The phone package contains discovery, transport, pairing, trust, capability clients, update flows, and Compose UI.
- **res/** — shared Android resources consumed by the app's main source set.

## Build and security impact

A manifest edit can change component exposure and permission behavior. A resource edit can affect all variants that inherit main resources. A package move can change generated class names, manifest references, and reflection/serialization behavior. Keep debug/bypass behavior out of main unless it is genuinely part of production behavior.

## Validation

Build all applicable variants after manifest/resource changes. Inspect the merged manifest and packaged resources, test runtime permission behavior, and verify exported component exposure. Update this README when the main source set adds a new top-level resource or code area.