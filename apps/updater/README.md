# Tether Windows updater

## Purpose

This directory contains the Windows update application used to replace or update Tether components independently of the running desktop UI or communication service. Keeping update installation in a separate process helps avoid locked binaries and allows the updater to coordinate service shutdown, file replacement, restart, and failure recovery.

## Project layout

- **Tether.Updater/** — executable updater project and its implementation.
- **assets/** — resources packaged with the updater. Keep asset references and project build actions aligned.

## Update safety

Treat update metadata and downloaded artifacts as untrusted until their origin, version, and integrity have been verified according to the release policy. Do not install an artifact solely because a server returned a URL or because the filename looks correct. Preserve the currently installed version or a defined rollback path until the new version is successfully staged.

The updater must coordinate service and UI shutdown without leaving the host permanently stopped. Handle locked files, insufficient permissions, disk exhaustion, interrupted download, interrupted replacement, and restart failure. Never log update credentials or private signing material.

## Integration and validation

The desktop UI initiates the user-facing update flow; release workflows publish artifacts and metadata; the installer owns initial deployment. Keep version parsing, artifact naming, signature/hash validation, and install layout consistent across these components.

Test no-update, valid update, invalid signature/hash, wrong version, network interruption, disk full, locked executable, service stop timeout, failed replacement, rollback, and restart. Update the child README when updater project or asset responsibilities change.