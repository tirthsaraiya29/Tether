# Android MDPI launcher assets

## Purpose

This folder documents launcher icon assets for Android's baseline MDPI density bucket. It provides the reference density for checking whether the other density-specific icon variants are proportionally and visually consistent.

## Resource maintenance

Keep the icon artwork aligned with the Tether brand and with the HDPI, XHDPI, XXHDPI, and XXXHDPI variants. Preserve the intended canvas, transparent padding, and silhouette so the icon does not appear to shift or change scale across devices.

## Validation

Build and install on an MDPI emulator/device, inspect launcher rendering, and compare the selected icon against other density buckets. Confirm adaptive icon declarations still take precedence on supported Android versions. Update this guide when the baseline icon resource changes.