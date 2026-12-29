# Windows service IPC relay

## Purpose

This package contains the Windows communication service's IPC event relay. It is the bridge for propagating supported internal events across the local process boundary, keeping service-side state changes available to the processes that need them without coupling every producer directly to every consumer.

## File guide

- **IpcEventRelay.cs** — receives or forwards the typed event messages used by the service's IPC integration. Keep event names, payload shape, sender/receiver expectations, and lifecycle behavior aligned with the shared IPC and event contracts.

## Security boundary

Local IPC is still an input boundary. Validate message origin, structure, size, and expected event type. Do not assume that a local process is trustworthy merely because it can reach a pipe. Events must not carry private keys, passwords, pairing codes, or authentication proofs. Do not use event delivery as an authorization shortcut for privileged actions.

Handle unavailable clients, broken pipes, malformed payloads, duplicate delivery, and service shutdown without deadlocks or unbounded retries. Event relay failures should be visible in diagnostics without leaking sensitive data.

## Validation

Test successful event delivery, missing subscribers, disconnected clients, malformed messages, repeated events, concurrent publishers, shutdown during delivery, and helper restart. When the IPC schema changes, update shared DTO/event definitions and all consuming processes in the same change.