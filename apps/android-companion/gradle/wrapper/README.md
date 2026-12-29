# Gradle wrapper distribution files

## Purpose

This directory contains the Gradle wrapper support files that allow maintainers and CI to invoke a known Gradle distribution without requiring a separately installed Gradle version.

## Wrapper contract

The wrapper properties file selects the distribution URL and related download/validation settings. Keep the distribution version aligned with the Android module's plugin compatibility and repository CI. The wrapper JAR is executable build tooling and should be updated only through a deliberate Gradle wrapper upgrade using a trusted distribution.

Do not commit downloaded distributions, caches, or local machine configuration. Do not point the wrapper at an untrusted mirror. Changes to wrapper settings affect every build launched through gradlew or gradlew.bat.

## Validation

Run the wrapper from a clean checkout on each supported developer OS. Confirm the expected Gradle version, verify that the Android module configures successfully, and run the normal build/test tasks. Update this guide when the wrapper distribution or verification behavior changes.