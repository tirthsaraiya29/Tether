# Linux connected-device state

## Purpose

This package maintains the Linux daemon's view of connected Tether peers. It connects transport-level peer identity with device/session state so protocol handlers can reason about the active device without treating network metadata as identity.

## Integration responsibilities

A candidate peer arrives through discovery and transport. Pairing establishes cryptographic identity; the trust subsystem persists the approved peer. Device management should then track the active connection and its lifecycle. Keep stable cryptographic identity separate from friendly name, IP address, interface, and other mutable metadata.

## Security and lifecycle rules

Reject duplicate or inconsistent registrations, clean up state on disconnect, and prevent a stale device record from inheriting a later connection's permissions. Concurrent reconnects and daemon restarts must not leave orphaned sessions. Do not log private identity material or persist session-only secrets as device metadata.

## Validation

Test first registration, already-trusted reconnect, identity mismatch, simultaneous connections, duplicate device IDs, abrupt disconnect, graceful close, daemon restart, and trust-store failure. Confirm that an untrusted device cannot acquire capability access by presenting a previously seen display name or network address.