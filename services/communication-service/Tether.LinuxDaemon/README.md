# Host communication and platform integration

## Purpose

Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `DaemonWorker.cs`

Hosted Linux daemon coordinator. It loads configuration, initializes identity/trust and platform services, then runs the daemon lifecycle.

### `Program.cs`

Implementation of the program responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Tether.LinuxDaemon.csproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

## Child directories

- **`Capabilities/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Common/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Config/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Desktop/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Devices/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Discovery/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`FileTransfer/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Input/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Pairing/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Protocol/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Security/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Sessions/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Terminal/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Transport/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Trust/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`systemd/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
