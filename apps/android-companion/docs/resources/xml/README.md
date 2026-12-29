# Android XML configuration resources

## Purpose

This directory documents Android XML resources that define platform configuration rather than ordinary UI values. Depending on the source set, these resources may describe shortcuts, network/security configuration, backup behavior, provider paths, or other framework-consumed declarations.

## Platform behavior

XML resources are interpreted by Android framework components and may be referenced by the manifest or Kotlin code. Their structure, schema, and resource identifiers are part of the app's platform contract. Keep exported-component behavior, permissions, URI grants, and security-sensitive settings explicit. Do not assume an XML file is inert because it contains no Kotlin code.

## Source-set placement

Place shared platform configuration under main only when it is intended for every applicable APK. Flavor/debug-specific XML must remain in the correct source set. Check the merged manifest and resource outputs after moving or renaming a configuration file.

## Validation

Validate XML syntax and schema expectations, build affected variants, and test the actual Android behavior on a device/emulator. For security-related declarations, test both allowed and denied paths. Update this guide when the XML resource categories change.