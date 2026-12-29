# Windows installation and removal

## Purpose

This directory contains the Windows-specific installer logic for Tether. It coordinates deployment of the communication service, interactive-session helper, desktop UI, updater, native Credential Provider, and required assets. It is a privileged system-change path and must be treated as part of Tether's security architecture.

## Installation responsibilities

Keep executable paths, service configuration, registry registration, file ACLs, firewall behavior, and startup settings aligned with the actual build outputs. The service and helper have different execution contexts; do not package or register them as if they were interchangeable. Credential Provider registration must be reversible and must not disable standard Windows sign-in options.

Upgrade logic must account for running processes, locked binaries, service restart order, version compatibility, and interrupted installation. Preserve user trust/configuration data unless a documented migration or explicit reset requires otherwise. Uninstall should remove Tether-owned components without deleting unrelated data or altering unrelated credential providers.

## Validation and recovery

Test clean install, same-version reinstall, supported upgrade paths, interrupted install, rollback, uninstall, service startup, helper launch, firewall behavior, and provider registration/removal. Validate sign-in and recovery in a disposable Windows VM, including phone unavailable, network unavailable, service stopped, and provider failure. Never use the only production workstation as the test target for Credential Provider changes.

Keep installer scripts synchronized with versioned-build workflow outputs and the project READMEs for every packaged component.