# Shared logging abstractions

## Purpose

This directory contains common logging interfaces, helpers, or conventions used by Tether host projects. Shared logging should make diagnostics consistent without coupling every service to one platform-specific logging implementation.

## Privacy and security

Logs are operational data and may be retained or collected. Do not write private keys, passwords, pairing codes, bearer tokens, authentication proofs, raw credential payloads, or unnecessary personal file paths. Prefer structured fields with stable event names and redacted identifiers. Be careful when logging exceptions from cryptographic, IPC, filesystem, or process-launch operations because exception messages can contain sensitive paths or values.

## Integration

Host projects may provide different logging providers depending on Windows service, Linux daemon, tests, or local development. Shared code should use the common abstraction and let the host configure sinks, levels, retention, and environment-specific behavior.

## Validation

Test that logging remains useful at expected levels, redacts sensitive values, and does not throw when a provider is unavailable. Verify that diagnostic failures do not break the main service operation. Update this README when logging interfaces or redaction conventions change.