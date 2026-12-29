# Host communication service family

## Purpose

This directory groups the host communication implementations and the Windows interactive-session bridge. The same Tether protocol must reach native operating-system capabilities on more than one host platform, but Windows and Linux have different privilege models, desktop APIs, session lifecycles, and packaging requirements. The projects are therefore separate implementations connected by shared protocol and behavioral contracts, not one cross-platform binary.

## Projects

- **`Tether.CommunicationService/`** — Windows service implementation. It owns the host TCP/TLS listener, device discovery, pairing, trust, session management, message routing, file-transfer authorization, capability dispatch, and service-side IPC. It runs in the Windows service context and must not assume it can directly interact with the active user's desktop.
- **`Tether.LinuxDaemon/`** — Linux host daemon. It implements the corresponding host protocol and adapts capabilities to Linux facilities, including session discovery, desktop access, input, terminal, file transfer, and systemd lifecycle integration. Desktop operations must account for the active Wayland/X11 session and its permission model.
- **`Tether.SessionHelper/`** — Windows helper for operations that must execute in the interactive user's session rather than in the isolated service session. Its IPC contract with the service is a privilege boundary and must authenticate/validate callers and messages.

## Request lifecycle

The phone discovers a host, establishes the protected control transport, completes the versioned pairing/trust checks, and sends a capability request. The host validates the message and authorization before dispatching it to the relevant capability implementation. Operations requiring desktop access cross the platform-specific session boundary. Results and failures return through the service protocol to the Android client.

Do not collapse discovery, transport authentication, pairing, trust, capability approval, and OS authorization into a single “connected” flag. Do not allow an authenticated phone to bypass per-operation checks.

## Change coordination

A protocol or shared DTO change must be reviewed on Android, Windows, and Linux together. A platform-specific feature change should preserve the common capability semantics while respecting native platform limitations. Service/helper IPC changes must update both ends and their tests. Installer and systemd changes belong in the relevant installer and daemon documentation.

## Validation

Build all affected projects, run targeted unit/integration tests, and exercise reconnect, stale trust, malformed input, timeout, daemon/service restart, session switch, desktop permission denial, and recovery paths. On Linux, test supported Wayland and X11 behavior rather than assuming a single desktop session. On Windows, test service-to-user-session behavior with a standard logged-in user and a locked session.