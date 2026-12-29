# Tether Android package namespace

## Purpose

This directory is the Tether-owned root package within the Android production source tree. It separates project code from Android framework and third-party namespaces and provides the parent for the phone application package.

## Child package

- **phone/** — the Android companion implementation. This package contains the application entry point, device discovery and connectivity, transport, pairing, identity/trust, capability clients, transfer/update workflows, security models, and the Compose UI package.

## Namespace and ownership rules

Keep Tether-owned production Kotlin classes under this namespace. Package moves affect fully qualified class names, manifest component references, test imports, serialization/reflection behavior, and generated build metadata. Search for all references before renaming or moving a package.

Do not place test-only classes, debug-only helpers, or variant-specific resources here unless the Gradle source-set layout explicitly requires it. Keep shared protocol semantics aligned with the Windows and Linux host implementations.

## Validation

Build all affected Android variants and run the relevant unit/instrumentation tests after package changes. Check manifest component names, reflection/serialization references, and release shrinker behavior. Update this README when the child package structure changes.