# Linux systemd integration

## Purpose

This directory contains systemd service integration for installing, starting, supervising, and stopping the Tether Linux daemon. These files define how the daemon is managed by the host operating system; they are operational policy and can affect boot behavior, privilege boundaries, restart loops, and access to system resources.

## Service-unit responsibilities

Keep the unit's executable path, user/group, working directory, environment, dependencies, restart policy, and hardening settings aligned with the actual installed daemon layout. Use the narrowest privileges and writable paths required by the implementation. Avoid granting broad filesystem, device, or capability access simply to make a feature work.

The daemon's system service context is not the same as a logged-in desktop session. Do not inject a developer's DBus address, home path, or runtime directory into a system-wide unit. Desktop integration must discover and bind to the intended session through the supported session mechanism.

## Install and upgrade coordination

The Linux installer owns placing the unit, setting permissions, enabling/disabling it, and reloading systemd after changes. Keep unit paths and installer behavior synchronized. Preserve a safe uninstall path and avoid deleting user trust or configuration data unless the user explicitly requests a full reset.

## Validation

Run systemd unit verification where available, then test fresh install, enable/start, stop/restart, daemon crash, upgrade, rollback, uninstall, permission denial, and boot startup. Inspect journal output for actionable diagnostics without leaking secrets. Test on a real system or disposable VM rather than assuming unit syntax alone proves correct runtime behavior.