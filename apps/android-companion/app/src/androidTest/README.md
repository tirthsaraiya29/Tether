# Android instrumentation tests

## Purpose

This source set contains Android instrumentation tests. Unlike JVM unit tests under src/test, these tests execute with an Android runtime on a device or emulator and can exercise framework APIs, Android Keystore behavior, package installation, permissions, and lifecycle behavior that cannot be represented accurately by plain JVM tests.

## Package structure

The java/ subtree follows the application's Kotlin package namespace. The leaf test package contains tests for Android platform behavior. Keep test classes close to the package and feature they validate so the relationship between implementation and coverage remains clear.

## Test expectations

Instrumentation tests should use isolated test identities and disposable app state. Never use a developer's real pairing keys, release keystore, or personal host trust store. Clean up created keys, files, notifications, and service state. Avoid tests that depend on a specific physical device unless the requirement is explicitly hardware-specific and the test is clearly marked.

Security-sensitive tests should verify negative outcomes as well as successful use: unavailable StrongBox, key-generation failure, invalid key state, permission denial, process recreation, and stale state. Do not weaken production requirements to make an emulator pass.

## Validation

Run the instrumentation task on an emulator/device with the required API level and hardware capabilities. A test skipped because the environment lacks StrongBox does not prove StrongBox behavior. Keep hardware-dependent expectations explicit and update this guide when new instrumentation categories are introduced.