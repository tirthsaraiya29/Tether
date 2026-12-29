# Android phone logic unit tests

## Purpose

This package contains JVM unit tests for the Android phone application's core logic. It is the regression boundary for behavior that can be exercised without booting an Android device, such as protocol/state handling, validation, security model logic, and deterministic client behavior.

## Test inventory

The files directly under this package should be documented here by class name and the contract each protects. Keep test names descriptive and map each test to its owning implementation under src/main/java/com/tether/phone. If a test requires a real Android framework service or hardware-backed key provider, move that coverage to the matching androidTest package rather than relying on incomplete JVM stubs.

## Test expectations

Cover both success and failure. Include malformed and missing inputs, invalid identity, stale session, timeout, cancellation, duplicate events, interrupted transfer, and corrupted persistence where applicable. Tests must not use real release signing material or personal host credentials.

## Validation

Run both normal and bypass JVM test tasks after shared-source changes. Confirm that variant-specific tests run in the intended variants and that a passing unit test is supplemented by instrumentation or integration testing for behavior that depends on Android hardware or services.