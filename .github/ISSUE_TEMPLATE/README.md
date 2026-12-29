# Issue intake templates

## Purpose

YAML forms rendered by GitHub to structure bug reports, feature requests and appreciation. Changes affect contributor issue intake.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `01-bug-report.yml`

Structured automation configuration consumed by GitHub Actions. It defines triggers, jobs, permissions and validation steps; changes affect CI/release behavior and should be reviewed for least privilege and secret exposure.

### `02-feature-request.yml`

Structured automation configuration consumed by GitHub Actions. It defines triggers, jobs, permissions and validation steps; changes affect CI/release behavior and should be reviewed for least privilege and secret exposure.

### `03-appreciation.yml`

Structured automation configuration consumed by GitHub Actions. It defines triggers, jobs, permissions and validation steps; changes affect CI/release behavior and should be reviewed for least privilege and secret exposure.

### `config.yml`

Structured automation configuration consumed by GitHub Actions. It defines triggers, jobs, permissions and validation steps; changes affect CI/release behavior and should be reviewed for least privilege and secret exposure.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
