# Android values resources

## Purpose

This folder documents Android values XML resources, including string, color, dimension, style, and other scalar resource definitions. Values resources provide named configuration consumed by the Android resource system and can affect UI text, layout, theming, and localization.

## Resource rules

Use stable, descriptive resource names and keep user-visible strings suitable for localization. Avoid embedding user data, secrets, or environment-specific values in resources. Shared values belong in the common main source set; flavor or build-type overrides should be deliberate and documented.

Resource names are generated into the app's resource namespace. Renaming or deleting a value can break Kotlin and XML references at compile time or change runtime appearance if a qualifier silently selects a different value.

## Validation

Build affected variants and inspect resource merge conflicts. Check long strings, localization behavior, accessibility text, dark/light themes, and dimension scaling on different screen sizes. Update this README when the values-resource categories or source-set mapping change.