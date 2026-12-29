# Tether shared contracts and primitives

## Purpose

The shared directory contains code and definitions reused across Tether host components. It is the contract layer between independently built services and applications: common constants, DTOs, event definitions, IPC structures, logging abstractions, network helpers, and security-related types live here so callers do not invent incompatible representations.

Shared code should be intentionally small and stable. A type belongs here when multiple projects need the same contract or behavior, not merely because moving it here is convenient.

## Structure

- **Tether.Shared/** — the common library consumed by host projects and other compatible components.
- **Constants/** — protocol and application constants that must stay consistent across consumers.
- **DTO/** — data-transfer objects used at service, IPC, or protocol boundaries. Treat property names, types, nullability, enum values, and serialization behavior as compatibility-sensitive.
- **Events/** — typed event contracts used to communicate state changes without tightly coupling producers and consumers.
- **Ipc/** — structures and definitions used across local process boundaries. These are security boundaries and must be validated like network input.
- **Logging/** — shared logging abstractions and safe structured logging conventions.
- **Network/** — shared network-related primitives and protocol support.
- **Security/** — shared security models and interfaces; platform-specific key operations remain in the owning platform project.

## Contract discipline

Do not place platform-specific APIs in a shared assembly unless all consumers can support them. Avoid exposing mutable implementation details across boundaries. Keep wire serialization explicit and versioned where compatibility requires it. Never include private key material, credentials, or secrets in shared DTOs or log payloads.

## Validation

Build every project that references the changed shared assembly. Run serialization/round-trip tests, malformed-input tests, and cross-platform CI when DTOs, protocol constants, or IPC contracts change. A shared contract change is incomplete until all producers and consumers agree on it. Update the child README when a new contract category is introduced.