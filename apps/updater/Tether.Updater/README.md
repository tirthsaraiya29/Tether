# Tether.Updater executable

## Purpose

This project implements the Windows updater process that performs application update installation outside the lifetime of the main desktop UI. It coordinates the update hand-off, staged artifact validation, replacement of installed files, and recovery from interrupted updates.

## Integration

The desktop UI owns the user-facing update prompt and initiates the hand-off. The release workflow publishes versioned artifacts. The updater owns installation execution. Keep those responsibilities separate so the UI does not need elevated file replacement logic and the updater does not invent its own release trust policy.

## Safety requirements

Validate the requested version, artifact location, integrity metadata, and expected install target before changing files. Do not trust a path or command line supplied by an untrusted process. Use bounded waits when stopping services or closing applications. Preserve rollback or a known-good state until the new installation is complete. Handle locked files, access denied, disk full, corrupt artifacts, and restart failure explicitly.

Do not log signing secrets, update tokens, or private user data. Keep temporary staging files in controlled locations and clean them up after success or failure.

## Validation

Test successful update, no-op/current version, invalid metadata, corrupt download, wrong hash/signature, locked files, service shutdown timeout, partial replacement, rollback, and restart. Test from a standard user context and the intended elevated installation context. Keep the installer and release workflow artifact names synchronized.