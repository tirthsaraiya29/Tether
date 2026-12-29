# Tether.DesktopUI application

## Purpose

This project contains the Windows desktop application layer for Tether. It owns the desktop process, presentation composition, user interaction, and UI-side integration with the local host service. It does not own the privileged network listener, device trust store, or operating-system enforcement logic; those remain in the host service and security projects.

## Child areas

- **Themes/** — desktop visual resources, styling, and reusable theme definitions. Keep theme changes consistent and accessible across the application.
- **Updates/** — UI-side update checking and user interaction. The separate Tether.Updater project performs installation and replacement.
- **assets/** — application-owned static resources such as icons and visual assets. Ensure project build actions and installer packaging include the intended files.

## Process and service boundary

The desktop application may start, connect to, or monitor the host service through supported local IPC. It must not assume that the service is running or that the user has administrative rights. Render authoritative service responses and surface unavailable, denied, interrupted, and failed states distinctly. Never treat local UI state as a substitute for host-side authorization.

## Validation

Build the project and test startup, service unavailable, IPC disconnect, reconnect, user session change, update prompt and hand-off, high-DPI scaling, keyboard navigation, and resource loading. Coordinate IPC changes with the service and shared DTO projects. Update this guide when the project adds a new major UI subsystem.