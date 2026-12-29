# Instrumentation test source namespace

## Purpose

This directory begins the Java/Kotlin package hierarchy for Android instrumentation tests. It contains no separate runtime or Gradle module; its purpose is to keep device-executed tests under the same package namespace as the Android application.

## Package layout

The child com/ directory begins the project's application namespace. Continue following the same namespace as production code so tests can be located and maintained alongside the implementation they exercise. The leaf package README documents the actual test class and its platform-specific behavior.

## Test design

Instrumentation tests execute on an Android device or emulator. Keep setup and teardown deterministic, use isolated test state, and avoid depending on a developer's personal phone or real paired host. Test only the Android platform behavior that requires instrumentation; put pure parsing, state, and protocol logic in JVM unit tests where possible.

## Validation

Run the instrumentation test task on the intended emulator/device and inspect skipped tests and environment assumptions. When adding a test package, update the nearest README with its specific purpose and test coverage.