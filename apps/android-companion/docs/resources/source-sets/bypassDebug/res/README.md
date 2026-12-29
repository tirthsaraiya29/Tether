# Bypass debug resource mapping

## Purpose

This documentation folder describes resources assigned to the bypass-debug Android variant. It exists to explain variant-specific packaging and is not compiled as an Android resource directory itself.

## Source-set isolation

Debug-only resources must remain separate from bypass-wide resources and from shared production resources. Keep diagnostics and test affordances out of release builds. Never store secrets or real test credentials in debug resources.

## Validation

Build bypass debug, bypass release, normal debug, and normal release after changing this mapping. Inspect merged resource and manifest output to confirm only the intended variant receives each declaration. Update this guide when the source-set layout changes.