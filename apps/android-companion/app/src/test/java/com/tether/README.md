# Tether Android unit-test namespace

## Purpose

This directory is the Tether-owned namespace root for Android JVM unit tests. It separates test code from production sources while keeping the same package structure for discoverability and ownership.

## Child package

- **phone/** — contains local JVM tests for the Android phone application. Use it for deterministic client logic and contracts that do not require an installed Android runtime.

## Test boundaries

Do not place instrumentation tests here. Tests that need Android Keystore, framework services, a real notification listener, or device-specific behavior belong under src/androidTest. Avoid using real release signing material, personal host state, or private credentials in unit tests.

## Validation

Run both normal and bypass unit-test tasks when shared production code changes. Update this README when test package structure or ownership changes.