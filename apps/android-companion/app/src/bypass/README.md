# Android bypass flavor source set

## Purpose

This source set contains resources and source additions that are compiled only into the bypass flavor of the Tether Android companion. It is intentionally separate from main and normal flavor sources so the resulting APK has an explicit, reviewable composition.

## Resource boundary

The res/ child directory contains Android resources selected by Gradle for the bypass flavor. Keep the source set focused on the bypass-specific experience and do not copy shared production resources here unless a flavor-specific override is intentional.

## Security and release policy

A bypass flavor is not equivalent to the normal production flavor. UI and documentation must describe the reduced or altered integrity guarantees accurately. Do not let bypass-only code or resources leak into normal variants, and do not use flavor selection as a substitute for host-side authorization or trust checks.

## Validation

Build bypass debug and bypass release variants and inspect their merged resources and manifest. Also build normal variants to confirm isolation. Update this README when the flavor's purpose or source-set composition changes.