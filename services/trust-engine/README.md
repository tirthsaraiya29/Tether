# Tether trust engine

## Purpose

The trust engine owns the host-side rules and lifecycle for trusted device relationships. It provides a clear separation between discovering a device, establishing its cryptographic identity during pairing, validating that identity on reconnect, and authorizing the capabilities available to that device.

## Trust model

Trust must be based on cryptographic identity material created or confirmed through the supported pairing protocol. Device names, IP addresses, mDNS records, and a successful TLS handshake are not sufficient. Existing pinned identities remain authoritative; a mismatch is a security failure that requires an explicit reset or rotation procedure.

Keep trust records protected, validate their integrity, and fail closed when records are corrupt or inaccessible. Capability grants must be distinct from peer identity: a paired device does not automatically receive every operation.

## Integration

The communication service consumes trust decisions during connection and request handling. Android stores the corresponding host pin. Platform-specific key providers and persistence mechanisms may differ, but the externally observable trust contract must remain compatible across Windows and Linux.

## Validation

Test first pairing, reconnect, pin mismatch, corrupt/missing store, permission denial, concurrent updates, identity rotation, unpair/reset, and daemon/service restart. Coordinate any trust schema or cryptographic identity change with Android, Windows, Linux, and release migration behavior.