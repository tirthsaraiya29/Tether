# Android JVM test package namespace

## Purpose

This directory is the com namespace root for local JVM unit tests in the Android app module. It contains no production code and does not run as an installed Android application.

## Namespace rules

Keep test packages aligned with the corresponding production namespace so each test suite has a clear implementation owner. The child tether/ package contains phone application tests.

## Test scope

Use this source set for deterministic logic that can run on the JVM, including model validation, protocol/state transitions, serialization, and security logic with controlled dependencies. Tests requiring real Android framework services, Keystore hardware, or device lifecycle belong under androidTest.

## Validation

Run the relevant normal/bypass unit-test Gradle tasks and verify that the expected test classes are discovered. Update this README when test namespace structure changes.