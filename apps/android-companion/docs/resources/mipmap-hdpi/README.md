# Android HDPI launcher assets

## Purpose

This folder documents launcher icon assets for Android's HDPI density bucket. These raster resources are selected by the Android resource system on devices whose display density maps to this qualifier.

## Resource maintenance

Keep the icon artwork consistent with the other mipmap density buckets. Use the correct pixel dimensions and preserve transparency where the asset format supports it. Do not replace one density bucket with a differently scaled copy without checking visual sharpness and file size.

## Validation

Build and install the app on an HDPI emulator or device, inspect the launcher icon, and verify that the correct density resource is selected. Check fallback and adaptive icon behavior separately. Update this guide when the HDPI asset set changes.