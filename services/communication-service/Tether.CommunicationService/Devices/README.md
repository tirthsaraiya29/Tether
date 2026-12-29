# Windows connected-device state

## Purpose

This package owns the host-side representation and lifecycle of Tether-connected devices. It is the device registry used by the communication service to associate a network peer with its current connection, trust state, and session context. It must not treat a discovered device as paired or a connected socket as an authorized device.

## File guide

- **`DeviceManager.cs`** — coordinates device registration, lookup, connection lifecycle, and cleanup. Keep concurrent connect/disconnect paths safe and ensure stale entries are removed when a session ends or the service restarts.
- **`TetherDevice.cs`** — represents an individual connected Tether peer and the state associated with it. Keep identity, display metadata, transport state, trust state, and granted capabilities distinct. Avoid storing secrets or treating mutable display names as stable identity.

## Integration

Discovery supplies candidate endpoints. Pairing and the trust store establish and persist peer identity. The transport layer owns the protected connection. Session management and the packet router consume the registered device state when dispatching requests. Android maintains the corresponding phone-side host record and pinned identity.

When changing the device model, inspect all consumers and serialization boundaries. A change to identity fields, lifecycle transitions, or capability representation may affect pairing, reconnect, session cleanup, audit records, and Android UI state.

## Validation

Exercise first connection, successful pairing, already-paired reconnect, identity mismatch, simultaneous connections, duplicate registration, abrupt disconnect, graceful close, service restart, and trust-store corruption. Verify that an untrusted or stale device cannot inherit a previous session's capability grants.