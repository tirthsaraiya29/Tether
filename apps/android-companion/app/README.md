# Android application module

## Purpose

This Gradle module produces the installable Tether Android companion APKs. It owns Android application metadata, production source, variant-specific source sets, resources, instrumentation tests, JVM unit tests, and shrinker rules. The module is not just a collection of Kotlin files: Gradle source-set and flavor configuration determines exactly what enters each APK.

## Module contents

- **build.gradle.kts** — Android plugin configuration, SDK levels, flavors/build types, dependencies, signing configuration, packaging, and test tasks. Changes here can alter the contents and security posture of every generated APK.
- **proguard-rules.pro** — shrinker/obfuscation keep rules needed by reflection, serialization, platform integrations, or security-sensitive code. Keep rules narrow and verify release builds after changes.
- **src/main/** — production manifest, common Kotlin implementation, and shared resources.
- **src/bypass/** and **src/bypassDebug/** — bypass-flavor and bypass-debug-only sources/resources. They must not leak into normal variants.
- **src/normalDebug/** — normal-debug-only resources and behavior. Keep development affordances out of release builds.
- **src/test/** — JVM unit tests for logic that can run without an Android device.
- **src/androidTest/** — instrumentation tests that require Android framework services on a device or emulator.

## Build variants and signing

The normal and bypass variants are distinct products with different source-set composition. Do not move a file between source sets based on convenience; inspect the Gradle variant matrix first. Release variants must use the configured release keystore and derive the expected signer pin from that same configured key. Do not add a hard-coded signing fallback or commit keystore credentials.

Use the Gradle wrapper from this directory. Typical validation includes normal/bypass debug assembly and the relevant unit-test tasks. Use the Windows wrapper script on Windows and the shell wrapper on macOS/Linux.

## Change impact and validation

Manifest changes affect permissions, exported components, intent filters, services, and receiver registration. Resource changes can affect only selected variants depending on source-set placement. Dependency changes affect app size, attack surface, and compatibility. Shrinker changes can cause release-only runtime failures.

After changing build configuration, assemble every affected variant. After changing application logic, run unit tests and instrumentation tests where platform behavior is involved. Check the final APK's manifest, signer, and included resources for release-sensitive changes.