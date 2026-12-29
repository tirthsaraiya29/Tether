# Linux host capability adapters

## Purpose

This package implements Linux-specific host operations exposed through Tether's capability model. It translates an authorized protocol request into a constrained Linux API or system operation. The package must respect Linux privilege separation, user-session boundaries, and distribution variation rather than assuming every host has the same commands or desktop stack.

## File guide

- **LinuxAdminManager.cs** — coordinates supported Linux administrative actions. Keep the operation set explicit and avoid arbitrary shell command construction. Validate arguments and privilege requirements on the host.
- **LinuxApplicationManager.cs** — enumerates and manages supported applications. Treat desktop-entry metadata, application IDs, and launch parameters as untrusted; report missing or unsupported launch targets.
- **LinuxHardwareExecutor.cs** — performs supported hardware/system operations through Linux facilities. Bound execution, handle missing utilities/devices, and report permission failures distinctly.
- **LinuxLaptopStateCollector.cs** — collects host state for the phone dashboard. Minimize collected information and avoid exposing sensitive user or process data.
- **LinuxMediaController.cs** — adapts supported media controls to Linux desktop/media-session facilities. Handle absent or multiple media sessions without selecting an unrelated user's session.
- **LinuxNotificationController.cs** — integrates with Linux notification facilities where supported. Keep notification access scoped to the correct desktop session and report unavailable services honestly.

## Platform and privilege boundaries

The daemon's service identity may differ from the logged-in desktop user. Desktop actions must cross a deliberate session boundary and should not inherit arbitrary environment state. Use allowlisted operations and safe argument passing. A trusted device is not a blanket authorization for all capabilities; enforce capability grants and per-operation policy before executing.

## Validation

Test missing utilities, denied privileges, unsupported distro/session, multiple user sessions, desktop bus unavailable, malformed arguments, command timeout, child-process failure, and daemon restart. Verify that no handler becomes an unrestricted shell or filesystem access path.