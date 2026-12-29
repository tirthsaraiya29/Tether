# Android bypass debug source set

## Purpose

This source set contains debug-only additions for the bypass Android flavor. Gradle merges it only when building the bypass debug variant. It is not a general bypass resource directory and must not be included in bypass release or normal APKs.

## Resource and build boundary

The res/ child directory contains resources intended for this exact variant. Keep diagnostics, development labels, test affordances, or debug-only configuration isolated here. Shared production resources belong under main; bypass-wide resources belong under bypass.

## Validation and safety

Build bypass debug, bypass release, normal debug, and normal release after changing this source set. Inspect merged resources and manifest outputs to ensure the debug-only content does not leak into release builds. Never place credentials, test private keys, or sensitive local configuration in a source set simply because it is debug-only.