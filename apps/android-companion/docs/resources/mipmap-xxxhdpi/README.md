# Android XXXHDPI launcher assets

## Purpose

This folder documents the highest-density raster launcher icon resources used by the Android companion. Android selects these assets on supported devices whose density maps to the XXXHDPI qualifier.

## Resource maintenance

Preserve the same icon geometry and brand treatment as the lower-density variants while providing enough source resolution for crisp rendering. Keep transparent padding and visual centering consistent. Avoid unnecessary duplicate large files and verify that the final APK contains only the expected resource.

## Validation

Build and install on an XXXHDPI emulator/device or inspect the resource through a density-aware preview. Compare scaling and sharpness with the other mipmap buckets and confirm adaptive icon behavior on API 26+. Update this guide when the XXXHDPI resource changes.