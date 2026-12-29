# Tether.Shared common library

## Purpose

Tether.Shared is the reusable managed library for common host-side types and primitives. It provides stable definitions that multiple services can consume without copying protocol constants, DTOs, event shapes, IPC models, or security abstractions into each project.

## Package contents

- **Constants/** — shared identifiers, protocol values, and application constants. Changes can affect multiple independent clients and services.
- **DTO/** — data-transfer objects crossing application, service, protocol, or IPC boundaries. Serialization shape and nullability are compatibility contracts.
- **Events/** — typed event definitions used by host components to publish state changes.
- **Ipc/** — local inter-process communication contracts. Treat every IPC payload as untrusted and validate it at the receiving process.
- **Logging/** — shared logging abstractions and conventions for structured, privacy-conscious diagnostics.
- **Network/** — common network primitives used by compatible host projects.
- **Security/** — common security types and abstractions. Platform-specific key storage and cryptographic provider operations remain in platform-owned projects.

## Design rules

Keep this library free of UI dependencies and platform-specific implementation details that cannot be supported by all consumers. Shared code should represent a real common contract, not merely relocate code with a single caller. Avoid mutable global state. Do not put secrets, private keys, authentication proofs, or sensitive personal data into shared DTOs or event payloads.

## Validation

Build every project that references Tether.Shared after changes. Add serialization round-trip and malformed-input tests for contract changes. Verify consumers on Windows and Linux, and coordinate Android wire-model changes when a DTO is serialized across the network. Update child READMEs when a new shared category is added.