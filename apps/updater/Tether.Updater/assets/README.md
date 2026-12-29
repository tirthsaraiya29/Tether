# Updater executable assets

## Purpose

This directory contains static resources packaged with the Tether Windows updater executable. Assets here belong to the updater process rather than the desktop UI or installer, unless a shared resource is explicitly referenced by more than one project.

## Packaging and maintenance

The updater project file determines whether assets are embedded or copied beside the executable. Keep resource paths stable and verify output after changing names or build actions. Do not rely on the current working directory because the updater may be launched by the desktop UI or installer from a different location.

Avoid credentials, signing keys, tokens, personal screenshots, and machine-specific configuration. Preserve third-party asset attribution and license terms.

## Validation

Build the updater and inspect its output directory and installer package. Test asset lookup when launched from the installed application path, not just from the IDE. Update this README when the asset inventory or packaging behavior changes.