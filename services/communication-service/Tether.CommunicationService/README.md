# Host communication and platform integration

## Purpose

Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `PipeServer.cs`

Implementation of the pipe server responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `PowerEventHub.cs`

Implementation of the power event hub responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `PowerEventNotifier.cs`

Implementation of the power event notifier responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `PowerEventWatcher.cs`

Implementation of the power event watcher responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Program.cs`

Implementation of the program responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Tether.CommunicationService.csproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

### `TetherWindowsService.cs`

Implementation of the tether windows service responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Worker.cs`

Implementation of the worker responsibility within host communication and platform integration. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `app.manifest`

Supporting file for this directory's host communication and platform integration subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.

### `appsettings.Development.json`

Configuration consumed by the associated build, runtime, installer or hosting tool. It supplies settings and packaging/deployment behavior; changes can affect reproducibility, runtime defaults or installation outcomes.

### `appsettings.json`

Configuration consumed by the associated build, runtime, installer or hosting tool. It supplies settings and packaging/deployment behavior; changes can affect reproducibility, runtime defaults or installation outcomes.

## Child directories

- **`Capabilities/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Devices/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Discovery/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`FileTransfer/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Ipc/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Pairing/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Properties/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Protocol/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Security/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Sessions/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Transport/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`Trust/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.
- **`assets/`**: Contains the Windows service, Linux daemon and Windows interactive-session helper implementing host-side protocol and OS integration.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
