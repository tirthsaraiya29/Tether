# Linux desktop-session integration

## Purpose

This package adapts Tether's host operations to the active Linux graphical session. Desktop access is not a single universal Linux API: Wayland and X11 expose different mechanisms, permissions, and capture/input behavior. The daemon must discover the current session and use the supported platform interface rather than assuming that a privileged background process can directly control the user's desktop.

## File guide

- **`LinuxDesktopManager.cs`** — coordinates desktop-session discovery and the available desktop capabilities. It should report the active session type, availability, and permission state accurately, and must not claim remote desktop support when the required session interface is unavailable.
- **`LinuxWaylandScreenCast.cs`** — integrates with the Wayland screen-cast path, including the compositor/portal-mediated capture flow where required. Preserve user consent and portal lifecycle; do not attempt to bypass compositor permission boundaries.

## Platform considerations

Wayland capture and input are permission-mediated and compositor-dependent. X11 has different access and security properties. A daemon running as a system service may not inherit the graphical session's environment, DBus address, runtime directory, or authorization. Session discovery and helper/desktop IPC must be robust across login, logout, lock, unlock, and user switching.

Do not hard-code GNOME-specific assumptions as universal Linux behavior. Unsupported desktop environments or missing portal services should produce a clear capability-unavailable result, not a crash or silent fallback to an insecure method.

## Validation

Test GNOME Wayland and X11 separately, including portal denial, user cancellation, missing DBus session, logout during capture, screen lock, multi-monitor selection, compositor restart, and daemon restart. Verify that frame capture and input stop when authorization or the target session ends. Coordinate protocol and UI status changes with the Android remote-desktop screen.