# Tether Android instrumentation namespace

## Purpose

This directory is the Tether-owned package root for Android instrumentation tests. It keeps device-executed tests separate from production code and from unrelated Android test packages.

## Child package

- **phone/** — tests for phone-side Android platform behavior. The current leaf README documents the unlock-key Keystore instrumentation test and its hardware/API assumptions.

## Test expectations

Instrumentation tests should validate real Android framework behavior and should use isolated test data. Do not depend on personal app state, production keys, real paired hosts, or a developer's daily-use device. Hardware-dependent security claims must be tested on hardware that actually provides the capability; an emulator result is not proof of StrongBox-backed behavior.

## Validation

Run the Android instrumentation task on the intended device/emulator and inspect skipped tests. Keep this namespace aligned with the production app package. Update the child README when new instrumentation test packages are added.