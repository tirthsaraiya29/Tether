# Windows desktop UI assets

## Purpose

This directory contains static assets owned by the Windows desktop UI, such as icons, illustrations, and other resources referenced by the application project. These assets affect the installed UI only when included by the project build and packaging configuration.

## Asset maintenance

Keep filenames stable and descriptive. Check project build actions and resource references before moving or renaming an asset. Avoid duplicating assets already owned by the installer or another platform unless the desktop UI requires a platform-specific version.

Do not include personal screenshots, private machine details, tokens, or generated build output. Preserve source attribution and license requirements for third-party artwork. Use appropriate resolution and formats for the actual UI surface.

## Validation

Build the desktop UI and verify every asset loads in the relevant windows and dialogs. Inspect high-DPI rendering and confirm installer packaging includes the expected resources. Update this guide when the asset inventory or ownership changes.