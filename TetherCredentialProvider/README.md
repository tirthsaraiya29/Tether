# Windows Credential Provider

## Purpose

Native COM integration with Windows LogonUI for phone-assisted sign-in and unlock. It depends on Windows Credential Provider interfaces, native helpers and the communication service; changes can affect sign-in availability and recovery.

## How it fits into Tether

This directory is a responsibility boundary within Tether. Read its files as a cooperating unit: the parent project supplies build/runtime configuration, neighboring directories provide collaborators, and shared contracts define cross-process or cross-platform expectations. The code is described by responsibility and integration rather than by individual source lines.

## File-by-file guide

### `Dll.cpp`

Implementation of the dll responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Dll.h`

Implementation of the dll responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TetherCredential.cpp`

Implements an individual Windows credential tile, its field state and authentication hand-off. It is central to the sign-in flow and must preserve secure credential handling and recovery.

### `TetherCredential.h`

Implementation of the tether credential responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TetherCredentialGlobals.cpp`

Implementation of the tether credential globals responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TetherCredentialGlobals.h`

Implementation of the tether credential globals responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `TetherCredentialProvider.vcxproj`

Build/project definition declaring target framework or toolchain, source inclusion, dependencies and build properties. Changes affect compilation and packaging.

### `TetherCredentialProvider.vcxproj.filters`

Supporting file for this directory's windows credential provider subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.

### `TetherProvider.cpp`

Implements the Windows Credential Provider COM object exposed to LogonUI. It enumerates credentials and fields for supported sign-in scenarios and coordinates credential lifecycle with Tether credential objects.

### `TetherProvider.h`

Implementation of the tether provider responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `Unregister.reg`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `common.h`

Implementation of the common responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `framework.h`

Implementation of the framework responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `guid.cpp`

Implementation of the guid responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `guid.h`

Implementation of the guid responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `helpers.cpp`

Implementation of the helpers responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `helpers.h`

Implementation of the helpers responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `register.reg`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `resource.h`

Implementation of the resource responsibility within windows credential provider. It owns the behavior indicated by its type/name and collaborates with neighboring services and shared contracts; it relies on relevant platform APIs, project dependencies and configuration. Changes can affect this subsystem's runtime behavior, so preserve callers, serialized contracts and failure handling.

### `resources.rc`

Declarative platform/resource configuration consumed by Android, WPF, Windows or the installer. It registers components, defines resources or applies platform policy; changes can affect launch behavior, UI or packaging.

### `tether.ico`

Static image/icon asset consumed by the app, website, documentation or installer. It affects presentation and packaged branding, not business logic.

### `tethercredentialprovider.def`

Supporting file for this directory's windows credential provider subsystem. Its consumer is determined by the extension and parent build/runtime configuration; review it with adjacent implementation and packaging rules.

### `tileimage.bmp`

Static image/icon asset consumed by the app, website, documentation or installer. It affects presentation and packaged branding, not business logic.

## Dependencies, requirements and impact

- **Needs:** the parent project's build configuration, shared contracts, relevant platform APIs and runtime settings. A source file is not independently deployable unless its project definition says so.
- **Used by:** the parent application/service and adjacent subsystems; protocol or serialized-contract changes may require coordinated Android, Windows and Linux updates.
- **Affects:** source changes alter runtime behavior; configuration changes alter builds, permissions or deployment; resource changes affect presentation/packaging; tests affect regression coverage. Security-sensitive paths must fail closed without silently removing recovery or ordinary authentication fallbacks.
- **Validation:** run the narrow project build/tests first, then relevant cross-platform CI and security checks. For identity, pairing, PAM, Credential Provider, installer or updater changes, exercise success and failure/recovery paths.

## Maintenance

This is a responsibility-level guide, not line-by-line commentary. Update it when files, ownership or integration contracts change. Never add secrets, credentials or machine-specific private paths.
