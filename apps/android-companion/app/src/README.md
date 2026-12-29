# Android source sets

## Purpose

This directory is the Android Gradle module's source-set boundary. Its children are not interchangeable folders: Gradle uses their names to decide which Kotlin sources and resources are compiled into normal, bypass, debug, release, unit-test, and instrumentation-test variants.

## Source-set map

- **main/** — production application manifest, common Kotlin implementation, and resources shared by the applicable variants.
- **bypass/** — resources and/or source additions unique to the bypass flavor. Keep them out of normal APKs.
- **bypassDebug/** — debug-only additions for the bypass flavor. These must not be included in bypass release or normal builds.
- **normalDebug/** — debug-only additions for the normal flavor. Keep development affordances out of release builds.
- **test/** — JVM unit tests. These run without installing the application and should cover deterministic logic and protocol/security behavior.
- **androidTest/** — instrumentation tests that run on an Android device or emulator and exercise Android framework services and device-dependent behavior.

## Build and security implications

A file's location can change the contents and behavior of a generated APK even if the source code itself is unchanged. Moving a resource between source sets can expose a debug or bypass resource in a production variant. Moving Kotlin code can alter which flavor contains a feature or test. Review the Gradle variant configuration before moving files.

Do not use source-set placement as the only security control for a sensitive host operation. The host must enforce authorization independently. Keep debug/bypass warnings and signing expectations aligned with the release policy.

## Validation

Build normal and bypass debug variants and every affected release variant. Run the unit tests and relevant instrumentation tests. Inspect the resulting APK manifest and packaged resources when source-set placement changes. Update this map when a source set is added, removed, or renamed.