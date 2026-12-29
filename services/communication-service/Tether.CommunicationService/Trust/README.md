# Windows host trust store

## Purpose

This package persists and exposes the host's trust relationship with paired Tether devices. Trust is based on cryptographic peer identity, not a device's advertised name, IP address, mDNS record, or successful TLS negotiation alone. This package is therefore part of the security boundary for reconnect and identity-change handling.

## File guide

- **`TrustStore.cs`** — stores, retrieves, and validates trusted peer identity records. Preserve integrity checks, access controls, atomic updates, and explicit handling of missing, malformed, or inaccessible storage.
- **`TrustStoreProviderBridge.cs`** — connects the trust store to the provider or platform-specific identity source used by the host. Keep provider failures distinguishable from “device not paired” and do not silently replace an authoritative stored pin.

## Trust invariants

A known peer must reconnect using the identity that was approved during pairing. A pin mismatch is a security event, not a normal reconnect failure and not an invitation to pair silently. Corrupt or inaccessible trust material must fail closed for protected operations. Removing or rotating trust must be an explicit user-visible action with clear consequences.

Do not store private keys in the trust store when a protected key provider is responsible for them. Avoid logging full key material or sensitive device metadata. Ensure concurrent updates cannot lose or partially overwrite trust records.

## Integration and validation

Pairing writes the trusted identity after mutual key confirmation. Transport validates the peer against the stored identity. Device/session management consumes the resulting trust state. Android maintains the corresponding pinned host record; changes to record encoding or identity semantics must be coordinated.

Test first pairing, reconnect, wrong-key mismatch, corrupt record, missing store, permission denial, concurrent writes, interrupted update, identity rotation, and explicit unpair/reset. Verify no path silently downgrades a failed pin check into a fresh trust relationship.