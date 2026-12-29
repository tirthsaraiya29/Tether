# Linux host pairing

## Purpose

This package implements the Linux daemon's host side of Tether's first-time pairing and peer-identity establishment. It must remain wire-compatible with the Android companion and Windows host implementation. Pairing is the process that turns a network candidate into a cryptographically verified peer; discovery and a successful TLS connection alone do not do that.

## Protocol responsibilities

Keep protocol version, short-lived pairing challenge, PAKE exchange, transcript construction, mutual key confirmation, and timeout behavior aligned with the shared contract. Pending pairing state must be scoped to a single attempt and peer, expire on schedule, and be removed after success, failure, disconnect, or cancellation. Do not accept a code or message from a different connection as part of an existing attempt.

After successful mutual confirmation, persist only the required peer identity/trust material through the trust subsystem. Existing pins remain authoritative. A changed key must produce a clear trust failure and require explicit reset rather than silent replacement.

## Validation

Test correct and incorrect pairing codes, expired attempts, replayed or out-of-order messages, malformed payloads, peer disconnect at every protocol phase, concurrent attempts, duplicate device identity, trust-store write failure, and daemon restart. Pairing changes require corresponding Android and Windows tests and review of cryptographic assumptions.