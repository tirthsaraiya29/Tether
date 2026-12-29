# Windows SessionHelper assets

## Purpose

This directory contains static resources packaged with the Windows interactive-session helper. These resources are owned by the helper process and should be kept separate from the CommunicationService and desktop UI asset sets unless a shared asset is intentionally referenced by multiple projects.

## Packaging rules

The SessionHelper project file determines whether each asset is embedded or copied to output. The installer must deploy the resulting helper files to the expected location. Avoid relying on the current working directory for resource lookup because the helper may be launched by the service in a different user/session context.

Do not include credentials, private keys, pairing material, personal screenshots, or machine-specific configuration. Preserve third-party asset attribution and licensing.

## Validation

Build the helper and inspect its output directory. Test resource lookup when launched by the service in a standard interactive session, after user switching, and following helper restart. Update this README when assets or packaging behavior change.