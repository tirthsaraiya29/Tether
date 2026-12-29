# Android instrumentation package namespace

## Purpose

This directory is the com namespace root for Android device-executed instrumentation tests. It contains package organization only; the tests themselves live in the deeper Tether phone package.

## Namespace rules

Keep the instrumentation package aligned with the production app's Java/Kotlin namespace. Package moves can affect test discovery, imports, manifest/test runner behavior, and the relationship between tests and the implementation they cover.

## Test boundary

This source tree is for tests that require an Android runtime or device services. Pure model, parser, and deterministic protocol tests should remain in the JVM unit-test source set. Use disposable test identities and state, never production signing material or a personal paired host.

## Validation

Run the instrumentation task on an emulator or device and confirm the expected package is discovered. Update this README when the test namespace or its child packages change.