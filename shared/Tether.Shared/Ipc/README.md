# Shared inter-process communication contracts

## Purpose

This directory contains shared models and definitions used when Tether processes communicate locally. The Windows service/helper boundary and other supported local process integrations depend on these contracts to exchange requests, results, and lifecycle events.

## Security boundary

Local IPC is not automatically trusted. Validate the sender, message type, payload size, required fields, and operation context at the receiving process. Do not treat a named pipe, Unix socket, or local connection as sufficient authorization by itself. Keep privileged actions behind host-side policy checks and avoid forwarding arbitrary commands.

IPC DTOs must not expose secrets or private key material unnecessarily. Ensure error responses are bounded and do not reveal internal paths, credentials, or stack traces.

## Compatibility and validation

Changes to message names, fields, enum values, or serialization require coordinated updates to both IPC endpoints and any shared consumers. Test malformed messages, wrong sender, stale session, disconnect, duplicate request, concurrent clients, and shutdown during an operation. Update this README when the IPC transport or contract categories change.