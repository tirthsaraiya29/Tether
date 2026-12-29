# Windows host session lifecycle

## Purpose

This package owns the lifecycle of active Tether communication sessions on the Windows host. It coordinates session creation, lookup, state transitions, and cleanup after normal closure or failure. A session is a scoped interaction with a particular peer; it must not become a permanent authorization grant simply because the device was paired once.

## File guide

- **`SessionManager.cs`** — creates and tracks active sessions and coordinates their lifecycle with device and transport state. It should reject duplicate or inconsistent session transitions and release resources when a peer disconnects or a session expires.

## Integration

The transport layer establishes the connection and provides peer identity. Device management associates that peer with a device record. Pairing/trust establishes whether the identity is known. The session manager then owns the active interaction lifecycle used by the packet router and capability handlers. Session-scoped authorization and transfer tokens must be invalidated when the session ends.

## Lifecycle invariants

Keep connected, trusted, paired, authorized, and active-session states separate. Handle simultaneous connection attempts and race conditions deterministically. A network interruption must not leave an apparently live session or permit stale operations to continue. Cleanup should be idempotent and should not allow an exception in one cleanup step to skip release of unrelated resources.

## Validation

Test normal connect/disconnect, abrupt socket close, timeout, reconnect, duplicate session creation, host sleep/resume, service restart, concurrent operations, cancellation, and cleanup exceptions. Confirm that stale session identifiers and authorization material cannot be reused after teardown.