# Shared data-transfer objects

## Purpose

This directory contains DTOs used to move structured data between Tether components. Depending on the type, a DTO may cross a process boundary, be serialized onto the network, or represent a typed request/response between internal services. Its shape is therefore part of an interface contract.

## Compatibility and validation

Treat property names, types, nullability, enum values, default values, and serializer behavior as compatibility-sensitive. Validate incoming data at the receiving boundary; deserialization success does not prove that a value is safe or authorized. Bound strings, collections, and payload sizes and reject unknown security-sensitive values rather than silently mapping them to permissive defaults.

Keep DTOs free of behavior that belongs in service handlers. Do not include private keys, passwords, tokens, pairing codes, or authentication proofs unless a protocol explicitly requires a short-lived proof and its exposure has been reviewed.

## Validation

Add serialization round-trip tests, malformed-input tests, and compatibility checks. Build every project that consumes the changed DTO and coordinate Android wire models when a DTO is network-visible. Update this README when new DTO families or serialization conventions are introduced.