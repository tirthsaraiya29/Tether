# Linux platform and session utilities

## Purpose

This package contains shared primitives used by the Linux daemon to understand the host platform and locate the active user session. Capability adapters should consume these results rather than independently guessing distro, desktop, or session details.

## File guide

- **PlatformDetection.cs** — identifies the relevant Linux/runtime environment and platform capabilities. Keep detection based on observable system information and distinguish an unsupported environment from a transient probe failure.
- **SessionFileReader.cs** — reads session metadata used by the daemon to locate the logged-in user's desktop context. Validate file ownership, permissions, format, and freshness; treat metadata as untrusted input and handle files disappearing during logout or switching.

## Integration

The daemon commonly runs outside the interactive desktop context. These utilities provide information needed by desktop, input, terminal, and session components to reach the correct user context safely. A system service must not assume its own environment variables describe the user's graphical session.

## Validation

Test missing or malformed session files, stale session records, multiple logged-in users, user switching, logout races, permission denial, and environments with no graphical session. Include both Wayland and X11 metadata. Avoid relying on one distribution's file layout unless that behavior is explicitly guarded and documented.