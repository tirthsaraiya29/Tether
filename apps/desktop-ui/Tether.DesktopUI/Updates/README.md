# Windows desktop update UI

## Purpose

This directory contains the desktop application's update-related presentation and coordination code. It informs the user about available releases, presents update status, and hands installation work to the separate Tether.Updater process. It should not directly replace binaries or duplicate updater installation logic.

## Update lifecycle

The UI may check release metadata, present version information, collect user confirmation, and initiate the updater hand-off. The updater owns artifact validation and installation. Keep the boundary clear so the UI cannot accidentally bypass integrity checks or leave a service stopped after a failed update.

## Trust and user experience

Treat release metadata and download status as untrusted until verified by the update subsystem. Display accurate version and progress information. Distinguish no update, update available, download failure, verification failure, installation failure, and restart required. Do not report success based solely on starting the updater process.

## Validation

Test no-update, available update, user cancellation, updater missing, updater launch failure, stale metadata, interrupted download, verification failure, install failure, and successful restart. Coordinate artifact naming and version parsing with the updater and versioned-build workflow. Update this README when the UI-side update flow changes.