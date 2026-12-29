# Tether installer assets

## Purpose

This directory contains static resources used by Tether installer packages. These assets are part of the installation experience and may be copied, embedded, or referenced by platform-specific installer scripts. They are not automatically included in the installed application simply because they are present here.

## Packaging rules

Keep installer artwork, icons, license notices, and other resources clearly named and referenced from the correct platform installer. Avoid duplicating platform-specific assets without a packaging reason. Verify that file paths and build outputs match what the installer expects after every move or rename.

Do not include private screenshots, credentials, signing keys, tokens, or machine-specific data. Preserve attribution and licensing for third-party assets.

## Validation

Build the relevant installer and inspect its contents. Test that resources render correctly during install and uninstall and that no stale or unused assets are shipped. Update this README when the asset inventory or platform consumers change.