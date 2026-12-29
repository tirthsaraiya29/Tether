# Normal debug resource mapping

## Purpose

This documentation folder describes Android resources assigned to the normal-debug source set. It records the variant boundary so debug-only presentation or diagnostics do not accidentally ship in the normal release APK.

## Source-set rules

Actual resources are compiled from the Android app module's Gradle source-set directories. This documentation folder is not a resource source directory. Keep normal-debug content in the correct source set and use main for resources intended to be shared by production variants.

## Validation

Build normal debug and normal release, then build bypass variants to verify isolation. Inspect merged resources and manifest output for any component or configuration changes. Update this guide when the normal-debug resource mapping changes.