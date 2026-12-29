# Bypass flavor Android resource mapping

## Purpose

This documentation directory describes the resource boundary used by the Android bypass flavor. It maps the resource content intended for the bypass APK and helps maintainers understand which declarations and assets are flavor-specific.

## Source-set rules

Actual Android resources are compiled from the app module's source-set tree. This documentation folder is not itself an Android resource directory. Keep bypass-only content under the bypass source set and do not copy it into main merely to share a filename or reference.

## Validation

Build bypass debug and release variants and inspect merged resources. Build normal variants to verify isolation. Update this README when the bypass resource categories or source-set mapping changes.