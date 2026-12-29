# Tether shared assets

## Purpose

This directory holds shared static assets used by the Tether repository where a platform-specific resource folder would be inappropriate. Assets may support branding, documentation, or packaging, but they are not executable application logic.

## Asset handling

Keep each asset in the directory that matches its actual consumer. Android drawable/mipmap resources belong in the Android source-set resource tree; Windows tile and installer assets belong with their native project or installer; documentation screenshots belong under docs/assets. Use this directory only for assets that are genuinely shared or repository-level.

Do not assume that an asset is packaged into every platform build. Build systems include resources according to explicit project references and source-set rules. If a shared asset is moved or renamed, search all references and update build, website, and documentation links.

## Quality and security

Avoid committing generated build output, private screenshots, machine-specific captures, or images containing personal information. Preserve source attribution and license requirements. Prefer appropriate dimensions and formats for the consuming platform, and avoid unnecessary duplication of large binaries.

## Validation

Check that every asset reference resolves, that packaging includes the intended resource, and that no variant accidentally receives a development-only asset. Update this README when the directory's asset categories or consumers change.