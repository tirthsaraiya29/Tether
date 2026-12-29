# Linux daemon configuration

## Purpose

This package defines how the Linux daemon selects its build profile and loads runtime configuration. Configuration controls listener behavior, host identity, and service defaults; it is operationally important and must not be treated as arbitrary user input.

## File guide

- **BuildProfile.cs** — represents build/runtime profile distinctions used by the daemon. Keep debug/development behavior separate from production defaults, especially for diagnostics, trust, and security checks.
- **LinuxDaemonConfig.cs** — defines and loads daemon configuration. Validate types, ranges, paths, and optional values; provide safe defaults only where the default is secure and unambiguous.

## Configuration rules

Do not put secrets, private keys, pairing codes, or credentials in checked-in configuration. Runtime secrets belong in the appropriate protected OS store or service-provided secret mechanism. Configuration errors should be explicit and actionable, but diagnostics must not echo sensitive values. Keep schema changes coordinated with installer and systemd defaults.

## Validation

Test missing configuration, malformed values, unknown keys, invalid ports, unwritable paths, permission-denied files, profile selection, and configuration changes across daemon restart. Confirm that production builds do not inherit development-only behavior and that a bad configuration cannot disable mandatory trust checks.