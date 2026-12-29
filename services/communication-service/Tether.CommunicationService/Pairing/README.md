# Windows host pairing protocol

## Purpose

This package implements the host side of first-time Tether device pairing. Pairing turns a reachable candidate into a cryptographically verified peer and establishes the identity material used for later pinned connections. It is not the same as discovery, TLS reachability, or capability approval.

## File guide

- **`PairingManager.cs`** — coordinates pending pairing requests, short-lived user confirmation, protocol state, and the transition from an unpaired candidate to a stored trusted device. Keep pending state scoped to the correct connection and expire abandoned attempts.
- **`PakeProtocol.cs`** — implements the password-authenticated key-exchange protocol used by the pairing flow. Preserve the exact transcript, message ordering, parameter validation, and mutual key-confirmation requirements. Do not replace cryptographic checks with comparison of the displayed pairing code alone.

## Protocol invariants

The Android client and host must agree on protocol version, message encoding, cryptographic suite identifiers, transcript construction, and failure behavior. A short-lived pairing code is an input to the authenticated exchange, not a reusable password or long-term credential. Pairing must fail on invalid rounds, mismatched transcript, expired attempt, unexpected message order, peer disconnect, or failed key confirmation.

After successful pairing, the host stores the peer identity through the trust subsystem. Existing pinned identities remain authoritative. A certificate or key mismatch must not silently downgrade into a fresh pairing; the user must explicitly reset the prior relationship.

## Validation

Test success, wrong code, expired code, replayed round, malformed message, out-of-order message, concurrent pairing, disconnect at every phase, duplicate device, trust-store write failure, and restart with pending state. Any cryptographic or wire-format change requires coordinated Android tests and independent review.