# Windows host file-transfer service

## Purpose

This package implements the Windows host side of Tether's file-transfer data plane. It is separate from the control-message listener: transfer traffic uses its own endpoint and authorization flow, while the control channel is used to coordinate and authorize the operation. Do not assume that a paired control connection automatically makes every transfer request valid.

## File guide

- **`FileTransferAuthMiddleware.cs`** — validates the authorization material presented to the transfer endpoint and binds it to the expected peer/session and permitted operation. Keep expiry, audience, replay protection, and failure behavior strict.
- **`FileTransferServer.cs`** — accepts and processes incoming transfer requests and payloads. It owns request validation, transfer lifecycle, bounded streaming, destination handling, and result reporting. Preserve cancellation and cleanup behavior for partial transfers.
- **`ProofReplayCache.cs`** — tracks recently used authorization proofs so a captured proof cannot be replayed within its validity window. Cache entries must be bounded and expire predictably.
- **`TokenStore.cs`** — stores and retrieves the short-lived authorization tokens or transfer credentials used by the transfer flow. Protect stored material, scope it to the intended peer/session, and remove expired or consumed entries.

## Threats and invariants

Treat file names, paths, sizes, metadata, and payload bytes as untrusted. Prevent path traversal, reparse-point/symlink escapes, reserved-name problems, overwrite surprises, disk exhaustion, and unbounded memory use. Enforce maximum sizes and timeouts. Do not trust a client-supplied path as an authorization decision. Ensure temporary files are cleaned up or safely recoverable after cancellation, crash, or disk-full conditions.

## Validation

Test valid small and large transfers, zero-byte files, interrupted streams, duplicate/replayed proofs, expired tokens, wrong-peer tokens, traversal attempts, reparse points, reserved Windows names, destination collisions, insufficient disk space, cancellation, and service restart during transfer. Verify that success is reported only after durable completion and that failures do not leave misleading partial files.