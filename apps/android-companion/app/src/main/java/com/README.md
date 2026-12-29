# Android application package namespace

## Purpose

This directory is the com namespace root for Tether's Android production Kotlin code. It provides the package boundary beneath which Tether-owned application classes are organized.

## Child package

- **tether/** — the Tether application namespace. Its phone/ child contains the Android companion implementation, including app lifecycle, host discovery, transport, pairing, trust, capability clients, update handling, and UI.

## Package maintenance

Keep all project-owned production classes under the intended namespace. Renaming or moving a package can affect fully qualified class names, manifest component declarations, test imports, serialization/reflection, and shrinker rules. Search all references before making namespace changes.

Do not use this package as a shortcut for putting debug-only or test-only classes into production. Keep those in the Gradle source sets designed for them.

## Validation

Build normal and bypass variants, run unit and instrumentation tests, and inspect manifest and shrinker behavior after package changes. Update this README if the child namespace structure changes.