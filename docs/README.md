# Tether technical documentation

## Purpose

The docs tree contains maintained technical material that explains Tether's architecture, platform behavior, security model, and supporting resources. It complements the root README, which is the repository's public entry point and setup overview. Documentation here should explain implemented behavior and point to the owning source directories; it must not quietly become a second, conflicting source of truth.

## Documentation areas

- **assets/** — images and other documentation media. Keep assets referenced from Markdown or project pages, and preserve their source/attribution requirements.
- **linux/** — Linux host setup, desktop integration, operational behavior, and platform-specific troubleshooting. Distinguish Wayland and X11 behavior and identify where distribution differences matter.
- **security/** — security architecture, threat analysis, review procedures, and security-sensitive operational guidance. Keep trust, pairing, authorization, recovery, and privileged execution distinct.
- Root-level documents in this directory describe cross-cutting architecture and implementation decisions that do not belong to a single platform folder.

## Documentation standards

Describe current implementation, not roadmap intent. When a feature is conditional, identify the platform, build variant, permission, or environment required. Avoid presenting a successful connection as proof of pairing or authorization. For security-sensitive flows, document failure behavior and recovery as carefully as the happy path.

Use links to the owning source/project README for implementation details. Keep examples free of real secrets, personal paths, private keys, and live tokens. Commands must be tested or clearly labelled as illustrative.

## Maintenance and validation

When code changes alter a protocol, trust boundary, platform requirement, installer, or recovery path, update the corresponding documentation in the same change. Check relative links, code fences, file paths, and command syntax. Remove stale claims instead of preserving them as historical fact. Update child documentation when new sections or asset categories are added.