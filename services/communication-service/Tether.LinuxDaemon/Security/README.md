# Linux daemon security and host identity

## Purpose

This package contains Linux-specific security support used by the daemon. Its job is to preserve host identity and security guarantees while adapting to Linux key-storage and permission facilities. Do not assume that the Linux implementation can reuse Windows TPM/CNG behavior or that every distribution exposes identical protected-key capabilities.

## Security expectations

Keep long-term host identity separate from display metadata and network addresses. Protect private key material with the supported OS facility and file permissions. If the required protection is unavailable, corrupted, or inaccessible, report that condition clearly; do not silently downgrade to an unprotected identity when the release policy requires protected storage.

Migration must be deliberate and versioned. Old identity material or pinned peers must not be accepted as current merely because a file exists. Security checks should describe observable state and must not be mistaken for authorization of a particular operation.

## Integration

Pairing establishes the peer relationship. The trust store persists approved identities. Transport validates the remote peer. Protocol and capability handlers enforce request-specific authorization. Keep these responsibilities separate and coordinate any identity encoding or migration change with Android and Windows.

## Validation

Test first initialization, existing identity load, missing/corrupt key files, permission denial, concurrent startup, identity rotation, migration, backup/restore, and daemon restart. Verify ownership and permissions on created files and ensure diagnostics never include private key material, pairing codes, or authentication proofs.