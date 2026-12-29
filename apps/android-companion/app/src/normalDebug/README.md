# Android normal debug source set

## Purpose

This source set contains debug-only additions for the normal Android flavor. Gradle includes it only in the normal debug variant. It is separate from common production sources and from the bypass flavor so development resources do not become part of a release APK.

## Resource boundary

The res/ child directory contains resources for the normal debug build. Keep debug labels, diagnostic affordances, and test-only resources here when they must not ship in normal release. Shared app resources belong under main.

## Validation

Build normal debug and normal release after changes, then build bypass variants to confirm source-set isolation. Inspect merged resources and manifest output where a resource or component registration changes. Never store secrets or personal device data in debug resources.