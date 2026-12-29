# Windows CommunicationService assets

## Purpose

This directory contains static resources owned by the Windows CommunicationService project. Service assets are not desktop UI artwork by default; they may be used for service packaging, metadata, diagnostics, or other project-specific resource references.

## Ownership and packaging

Check the project file and installer references before adding or moving an asset. A file present in the repository is not automatically embedded or copied into the installed service. Keep resource build actions explicit and ensure the installer stages the exact output expected by the service.

Avoid duplicating UI assets or installer assets unless the service has a distinct runtime need. Do not store certificates, private keys, tokens, user data, or machine-specific configuration here.

## Validation

Build the service and inspect output contents after resource changes. Verify that runtime resource lookup works from the installed service directory, not only from an IDE working directory. Update this README when the asset inventory or runtime consumer changes.