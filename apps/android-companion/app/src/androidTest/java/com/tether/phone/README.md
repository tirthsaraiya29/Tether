# Android Keystore instrumentation test

## Purpose

This package contains device-executed tests for the Android phone application's protected unlock-key behavior. The current test class, UnlockKeyKeystoreTest.kt, validates key-management behavior that depends on Android Keystore and cannot be fully proven by a plain JVM test.

## File guide

- **UnlockKeyKeystoreTest.kt** — exercises the unlock-key keystore contract on an Android runtime. It protects the expected behavior around key creation/access and the platform-backed storage used by Tether's unlock flow. Keep assertions aligned with the current key alias and security policy rather than assuming emulator hardware provides the same protection as a supported physical device.

## Security considerations

Do not use production keys or a real paired host in this test. Test data must be disposable. A test environment without usable StrongBox must not cause production code to silently downgrade if StrongBox is a release requirement. Distinguish unsupported hardware from a genuine implementation failure and make skips visible in CI.

## Validation

Run the instrumentation test on a device/emulator with the required Android API level. Where hardware-backed guarantees are claimed, use a device that actually provides the relevant hardware and verify the key security level. Clean up test keys and state after execution.