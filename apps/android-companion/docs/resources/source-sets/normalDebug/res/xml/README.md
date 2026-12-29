# Normal debug XML resource mapping

## Purpose

This documentation folder describes XML declarations assigned to the normal-debug Android source set. XML resources can affect framework behavior, component registration, shortcut definitions, and application policy; they should be reviewed with the same care as Kotlin code.

## Maintenance

Keep debug-only XML separate from main and release source sets. Validate references, exported-component settings, permissions, and framework schema requirements. Do not place credentials, personal paths, or sensitive test configuration in XML.

## Validation

Build normal debug and release variants and inspect merged manifest/resource output. Verify that debug-only declarations are absent from release and bypass APKs. Update this README when the XML mapping changes.