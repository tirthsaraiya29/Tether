# Windows Tether CommunicationService

## Purpose

This project is the Windows host-side communication service. It runs independently of the desktop UI, owns the Windows control-channel listener and device/session lifecycle, and coordinates host capability execution. It is a privileged service boundary, so network input and local IPC must be validated before they can reach operating-system operations.

## Main entry points and configuration

- **Program.cs** — service composition and process startup. It wires dependencies and configures the host.
- **Worker.cs** — background worker lifecycle and service execution coordination.
- **TetherWindowsService.cs** — Windows service integration and operating-system lifecycle.
- **PipeServer.cs** — local IPC server used for communication with the interactive-session helper or other supported local clients.
- **PowerEventHub.cs, PowerEventNotifier.cs, PowerEventWatcher.cs** — power-event observation and propagation to relevant service components.
- **Tether.CommunicationService.csproj** — target framework, source inclusion, references, and build properties.
- **app.manifest** — Windows application manifest and execution/platform declarations.
- **appsettings.json / appsettings.Development.json** — runtime and development configuration. Keep secrets outside checked-in configuration.
- **Properties/launchSettings.json** — development launch profiles only.

## Functional packages

Capabilities, Devices, Discovery, FileTransfer, Ipc, Pairing, Protocol, Security, Sessions, Transport, and Trust are separated into child packages. Each owns a narrow responsibility. The root project coordinates them; it should not duplicate their policy or cryptographic implementation.

## Security model

Discovery is not authentication. TLS transport does not replace pinned identity checks. Pairing does not automatically authorize every capability. The service must validate device trust, session state, capability grants, and operation-specific policy before executing privileged actions. The Windows service cannot assume it runs inside the user's interactive desktop; use the SessionHelper boundary for operations that require that context.

## Validation

Build the Windows project with the supported .NET SDK. Run managed tests and cross-platform CI. Exercise service start/stop, malformed network input, trust mismatch, pairing failure, helper IPC failure, user logoff, power events, and restart recovery. Keep the Windows project behavior synchronized with Android and Linux protocol contracts.