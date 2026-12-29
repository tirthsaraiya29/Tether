# Bypass debug XML resource mapping

## Purpose

This documentation folder describes XML resources assigned to the bypass-debug source set. These resources can affect Android framework behavior when the bypass-debug APK is installed, so their source-set placement and declarations must be reviewed carefully.

## Maintenance

Keep debug-only XML declarations isolated from bypass release and normal variants. Validate any permission, provider, shortcut, or component behavior represented by the XML. Do not use debug configuration to bypass production host-side authorization or trust enforcement.

## Validation

Check XML syntax and build all relevant variants. Inspect the merged manifest/resource outputs and verify that debug-only declarations are absent from release APKs. Update this guide when the XML mapping changes.