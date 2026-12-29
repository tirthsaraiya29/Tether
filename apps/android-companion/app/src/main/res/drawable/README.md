# Android application module

## Purpose

Installable app build configuration, production sources, variant resources and tests. Gradle variants produce normal/bypass debug and release APKs.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `ic_launcher_background.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_launcher_foreground.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_shortcut_lock.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_shortcut_reboot.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_shortcut_shutdown.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_shortcut_sleep.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `ic_shortcut_unlock.xml`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
