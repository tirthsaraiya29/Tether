# Repository directory

## Purpose

Supporting files for this directory's subsystem.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `App.xaml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `App.xaml.cs`

Implementation of the app.xaml responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `AssemblyInfo.cs`

Implementation of the assembly info responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `DesktopNotification.cs`

Implementation of the desktop notification responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `MainWindow.xaml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `MainWindow.xaml.cs`

Implementation of the main window.xaml responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `ServiceControl.cs`

Implementation of the service control responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Tether.DesktopUI.csproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

### `WindowsAccountDetector.cs`

Implementation of the windows account detector responsibility within repository directory. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `app.manifest`

Supporting file for this directory's repository directory subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.

## Child directories

- **`Themes/`**: Supporting files for this directory's subsystem.
- **`Updates/`**: Supporting files for this directory's subsystem.
- **`assets/`**: Supporting files for this directory's subsystem.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
