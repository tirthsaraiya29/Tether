# Android drawable resources

## Purpose

This documentation folder describes drawable resources used by the Android companion. Drawable resources provide scalable vector artwork, shape definitions, selectors, and other visual assets referenced by layouts and Compose/resource APIs.

## Usage and ownership

Keep app-wide drawables in the shared main resource set when every flavor should use them. Place a flavor-specific override only in the source set whose APK should receive it. Resource names become generated Android identifiers, so renaming a drawable requires updating all Kotlin, XML, and manifest references.

## Design and implementation guidance

Prefer vector or shape resources for simple scalable UI artwork. Use raster assets only when the source requires them. Keep density and scaling behavior intentional, avoid oversized duplicate assets, and provide accessible descriptions at the UI component that presents meaningful imagery. A drawable's presence does not automatically make it accessible.

## Validation

Build each affected variant, inspect resource-merging output, and verify that references resolve in debug and release. Confirm that bypass-only or debug-only graphics do not appear in normal release APKs. Update this guide when the documented drawable category or its source-set ownership changes.