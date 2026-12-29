# Android JVM unit tests

## Purpose

This source set contains local unit tests for the Android companion. Gradle runs these tests on the JVM without installing the app on a device. Use it for deterministic business logic, state handling, serialization, validation, protocol models, and security behavior that can be tested through controlled dependencies.

## Package layout

The java/ subtree follows the production Kotlin package namespace. Keep tests under the matching package so the owning implementation and its regression coverage remain easy to locate. The leaf package README should describe the concrete test classes and the behavior they protect.

## Test design

Prefer isolated inputs and explicit assertions. Avoid real network access, real host devices, production keys, personal file paths, and tests that depend on a particular Android UI timing. Use fakes or mocks for platform services, but do not mistake a mock for proof that the actual Android framework behaves the same way.

Security tests should cover rejected inputs, invalid trust state, replay, missing permission, and failure cleanup as well as success. Do not weaken production security requirements for test convenience.

## Validation

Run the normal and bypass unit-test tasks when shared source is changed. Keep test dependencies scoped to the test configuration and update this README when new test categories are introduced.