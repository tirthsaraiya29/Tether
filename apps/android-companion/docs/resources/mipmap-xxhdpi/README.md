# Android XXHDPI launcher assets

## Purpose

This folder documents launcher icon assets for Android's XXHDPI density bucket. These resources provide the higher-resolution raster icon selected by Android on devices using the XXHDPI qualifier.

## Resource maintenance

Keep the icon visually consistent with the other density buckets. Preserve the intended shape, alignment, transparent padding, and edge quality. Do not use a low-resolution asset enlarged to fit this bucket; it will blur on high-density displays. Ensure adaptive icon foreground/background resources remain aligned with the same brand artwork.

## Validation

Build and install on an XXHDPI emulator/device, inspect launcher and app-switcher rendering, and compare with adjacent density variants. Confirm that resource selection does not change between normal and bypass APKs unless intentionally configured. Update this guide when the XXHDPI asset set changes.