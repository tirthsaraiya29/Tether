# Bypass flavor XML resources

## Purpose

This documentation folder describes XML configuration resources assigned to the Android bypass flavor. Such files may be consumed by Android framework components or referenced by the manifest and application code, so their behavior must be reviewed as platform configuration rather than passive text.

## Maintenance

Keep bypass-only XML declarations in the matching Gradle source set. Validate exported components, permissions, provider paths, intent filters, and other security-relevant attributes. Do not assume that a bypass flavor can safely weaken host-side authorization or trust checks.

## Validation

Validate XML syntax, build bypass debug and release, inspect merged manifest/resources, and confirm that normal APKs do not contain bypass-only declarations. Update this guide when the XML inventory or its role changes.