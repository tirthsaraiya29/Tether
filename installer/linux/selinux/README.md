# Tether SELinux policy

## Purpose

This directory contains SELinux policy support for the Tether Linux daemon and its installer. The policy allows the daemon to perform only the system operations and access only the files, sockets, and resources required by its supported features when SELinux is enforcing.

## Policy discipline

Keep type definitions, file contexts, and allow rules narrow. Do not use broad permissions to silence an unexplained denial. Every new permission should map to a documented daemon operation and an actual runtime requirement. Avoid allowing access to user home directories, unrelated processes, or arbitrary device nodes unless a specific reviewed feature requires it.

Policy must remain aligned with daemon paths, service identity, systemd unit configuration, and installer file ownership. A policy that compiles but does not match the installed paths is not a working deployment.

## Validation

Build/install the policy on a disposable SELinux-enforcing system. Test daemon startup and each operation requiring policy access, inspect AVC denials, and verify that allowed access is limited to the intended resources. Test upgrade and uninstall behavior. Update this README when policy modules or labels change.