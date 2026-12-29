# Adaptive launcher icon resources

## Purpose

This folder documents Android launcher icon resources using the any-density API 26+ qualifier. These resources allow supported Android launchers to render the app icon using adaptive foreground/background layers rather than relying only on a single flattened bitmap.

## Platform behavior

The resource names and XML declarations must match the Android manifest and the icon assets in the density-specific mipmap folders. Keep foreground and background artwork aligned with the Tether brand and ensure the icon remains recognizable when the launcher applies different masks.

## Validation

Build the Android APK and inspect the installed launcher icon on API 26+ devices and emulators. Test different launcher masks, light/dark launcher surfaces, and icon scaling. Confirm that fallback icons remain available for older API levels and that normal/bypass variants do not unintentionally diverge. Update this guide when adaptive icon resources or references change.