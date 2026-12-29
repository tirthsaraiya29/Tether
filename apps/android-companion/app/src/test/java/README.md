# Android unit-test package hierarchy

## Purpose

This directory begins the Java/Kotlin package namespace for local JVM unit tests in the Android module. It is a source organization boundary, not a separate module or runtime.

## Package layout

The child com/ directory leads into Tether's application namespace. Keep the namespace aligned with production code and place test classes in the package that owns the behavior being tested. The leaf package README documents the actual test inventory.

## Scope

Tests in this tree should run without a device wherever possible. Use them for deterministic state, model, parser, serialization, and protocol behavior. Tests that need Android Keystore, system services, a real notification manager, or device lifecycle belong in androidTest.

## Validation

Run the Gradle unit-test tasks for the affected variant and confirm that tests are not silently skipped due to an incorrect source-set or package path. Update the nearest README when the test package structure changes.