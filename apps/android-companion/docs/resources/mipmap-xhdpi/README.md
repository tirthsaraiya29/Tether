# Android XHDPI launcher assets

## Purpose

This folder documents launcher icon assets for Android's XHDPI density bucket. The Android resource system selects these raster assets on devices whose logical display density maps to XHDPI.

## Resource maintenance

Keep the artwork, silhouette, transparent padding, and visual center consistent with the other density variants. The XHDPI file should be rendered or exported at its intended dimensions rather than produced by repeatedly scaling a lower-resolution asset. Avoid introducing a different icon treatment in one density bucket.

## Validation

Build and install on an XHDPI emulator/device and inspect the launcher icon at common launcher sizes. Compare with MDPI, HDPI, XXHDPI, and XXXHDPI rendering and confirm adaptive icons remain correct on supported API levels. Update this guide when the XHDPI asset changes.