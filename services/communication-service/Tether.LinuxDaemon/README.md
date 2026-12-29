# Tether Linux host daemon

## Purpose

The Linux daemon is Tether's host-side background process for Linux computers. It exposes the host protocol to the Android companion and adapts authenticated requests to Linux services, desktop sessions, input facilities, file operations, and system information. It is the Linux counterpart to the Windows CommunicationService, but it is not expected to share Windows-specific APIs or assumptions.

## Runtime entry points

- **Program.cs** — process entry point and host construction. Keep command-line/service startup, dependency registration, logging, and shutdown behavior deterministic.
- **DaemonWorker.cs** — hosted daemon lifecycle coordinator. It initializes configured platform services, identity and trust state, network listeners, and background tasks, then coordinates graceful cancellation and shutdown.
- **Tether.LinuxDaemon.csproj** — defines the .NET target, compilation inputs, dependencies, and packaging properties for the Linux daemon.

## Subsystems

- **Capabilities/** — Linux implementations of supported host capabilities, including administration, application management, hardware actions, media, notifications, and host-state collection.
- **Common/** — shared Linux platform detection and session discovery helpers.
- **Config/** — build-profile and daemon configuration parsing/defaults.
- **Desktop/** — graphical session discovery and screen-capture integration, including Wayland portal behavior.
- **Devices/, Discovery/, Pairing/, Protocol/, Transport/, and Trust/** — Linux implementations of the corresponding host communication boundaries.
- **FileTransfer/, Input/, and Terminal/** — transfer, input, and remote terminal capability paths.
- **Security/ and Sessions/** — identity/security and active session lifecycle.
- **systemd/** — service unit and deployment integration for daemon startup and supervision.

## Linux-specific constraints

Do not assume a system daemon has the active user's graphical environment. Desktop integration must account for DBus, runtime directory, Wayland/X11, compositor portals, permissions, user switching, and logout. Privileged system operations must be narrowly scoped and must not turn the daemon into an arbitrary command-execution endpoint. Keep systemd hardening and filesystem permissions aligned with the daemon's actual needs.

## Validation

Build the Linux daemon on the supported .NET toolchain. Test startup, configuration errors, missing permissions, systemd restart, network reconnect, user login/logout, Wayland and X11 sessions, and graceful shutdown. Cross-platform protocol changes must also be tested against Android and Windows implementations.