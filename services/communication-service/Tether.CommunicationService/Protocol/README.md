# Windows control protocol and message routing

## Purpose

This package defines and routes host-side Tether control messages after they arrive over the protected transport. It is the point where serialized requests become typed operations and where protocol-level authorization, replay checks, and unlock-specific rules are applied before a handler is allowed to act.

## File guide

- **`PacketRouter.cs`** — dispatches validated messages to session, capability, transfer, and security operations. Keep routing explicit and ensure each sensitive command reaches its authorization check before execution.
- **`ReplayGuard.cs`** — rejects duplicate or stale messages where replay protection is required. Preserve sequence/window semantics and bounded state across concurrent sessions.
- **`TetherMessages.cs`** — contains protocol message definitions and related serialization contracts. Field names, types, optionality, enum values, and version behavior are wire compatibility concerns shared with the Kotlin client.
- **`UnlockAuthorizationService.cs`** — validates authorization for unlock-related requests. Keep proof freshness, device identity, attempt limits, and host-side policy checks independent of UI state.

## Contract rules

A syntactically valid message is not necessarily authorized. Validate frame and payload size before deserialization, reject unknown or invalid enum values safely, and avoid permissive defaults for security-sensitive fields. Do not infer capability grants from a message type or from the fact that a socket is encrypted.

Changes to message definitions must be coordinated with Android's corresponding protocol models and tests. If a change is intentionally versioned, preserve clear compatibility and rejection behavior rather than relying on accidental serializer defaults.

## Validation

Test malformed JSON/binary payloads as applicable, missing fields, unknown message types, oversized frames, replay, wrong peer identity, unauthorized capability, stale unlock proof, and router handler exceptions. Confirm that one invalid message cannot terminate unrelated sessions or leave a partially authorized operation running.