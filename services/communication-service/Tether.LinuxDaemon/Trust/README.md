# Linux host trust records

## Purpose

This package persists and reads the Linux daemon's approved peer identities. A trusted peer is identified by cryptographic material established during pairing, not by a display name, IP address, or discovery response.

## Trust rules

Store only the identity and metadata needed for the trust decision. Protect records with appropriate ownership and filesystem permissions, validate record format and integrity, and handle atomic updates so a crash cannot leave a partially written trust database. Treat missing, malformed, or inaccessible records as an explicit trust-state failure.

A known peer must reconnect using its approved identity. A pin mismatch must not silently become a new pairing. Removing or rotating trust must be an explicit user-authorized operation. Session tokens and short-lived proofs do not belong in long-term device records.

## Integration

The pairing package writes trust after mutual key confirmation. Transport checks the connecting peer against stored identity. Device and session management consume the result. Android stores the reciprocal host pin; changes to identity representation or rotation rules must be coordinated across both ends and Windows.

## Validation

Test first pairing, normal reconnect, wrong-key mismatch, corrupt record, missing directory, permission denial, concurrent writes, interrupted update, explicit unpair, identity rotation, and daemon restart. Confirm that no failure path silently disables pin checking.