# Linux daemon session lifecycle

## Purpose

This package owns active Tether session state on the Linux host. A session binds a connected peer to a period of interaction and the relevant host/user context. It is not a permanent device identity or a blanket capability grant.

## Responsibilities

Track session creation, state transitions, activity, expiration, and teardown. Bind sessions to the peer identity established by transport and trust checks. Ensure desktop, input, terminal, and transfer operations use the correct active session and cannot continue after that session has been revoked or closed.

Linux sessions can outlive or change independently of the daemon process. User logout, desktop lock, graphical session replacement, DBus loss, network interruption, and system suspend/resume must be reflected in session state. Avoid assuming the daemon's systemd process lifetime matches the interactive user's session lifetime.

## Lifecycle invariants

Cleanup should be idempotent. Expired sessions must release sockets, child processes, temporary files, and authorization material. A reconnect must create or restore only the state permitted by the trust and protocol rules; it must not inherit stale input or terminal sessions.

## Validation

Test normal close, abrupt peer disconnect, idle timeout, host suspend/resume, user logout, user switch, desktop session replacement, daemon restart, duplicate session creation, and cleanup exceptions. Confirm that a closed or stale session cannot be used to issue host operations.