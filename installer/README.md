# Tether installers and deployment assets

## Purpose

The installer tree packages Tether's host components and configures the operating-system integration required to run them. It is the boundary between build outputs and a user's machine. Installer changes can alter service identity, file permissions, registry state, firewall rules, systemd configuration, update behavior, and recovery/uninstall guarantees.

## Platform layout

- **windows/** — Windows installation and removal logic, including service registration, native Credential Provider integration, application assets, and upgrade behavior. Preserve the distinction between the privileged communication service, interactive-session helper, desktop UI, updater, and Credential Provider.
- **linux/** — Linux installation and removal logic for the daemon, required directories, permissions, service registration, and distribution-facing package scripts.
- **linux/selinux/** — SELinux policy and supporting material for hosts enforcing SELinux. Keep policy limited to the exact daemon operations and paths that require access.
- **assets/** — shared installer resources. Check each asset's consumers and ensure build/packaging references remain valid.

## Installation invariants

Installers must be repeatable and safe to upgrade. Validate downloaded or staged artifacts before installing them. Do not overwrite user trust/configuration data without an explicit migration or reset policy. Apply least privilege to service accounts, file ACLs, Linux ownership/modes, and SELinux policy. Do not weaken OS protections to make a feature appear available.

Uninstall must remove components owned by Tether without deleting unrelated system data or silently destroying user data. Preserve a documented recovery path for failures during service replacement, provider registration, or package upgrades.

## Validation

Test clean install, same-version reinstall, upgrade from supported prior versions, interrupted install, rollback, uninstall, service start/stop, permissions, firewall behavior, and stale-file cleanup. On Windows, test provider registration and ordinary sign-in recovery in a VM. On Linux, test systemd startup and SELinux-enforcing behavior where supported. Keep installer scripts and the corresponding service/project documentation synchronized.