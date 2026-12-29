# Tether.TrustEngine project

## Purpose

This project contains the concrete host-side trust engine implementation. It coordinates the rules and persistence that determine whether a previously paired device remains trusted and whether its identity is valid for a new connection or operation.

## Trust lifecycle

A device begins as an untrusted discovery candidate. Pairing establishes its cryptographic identity through the supported exchange. The trust engine persists the approved identity and supplies the result to transport, device, session, and protocol components. A reconnect must match the approved identity; display names, addresses, and discovery metadata are not identity.

## Security requirements

Treat missing, corrupt, inaccessible, or inconsistent trust records as explicit failures. Do not silently replace a pin or downgrade a failed check into a fresh pairing. Keep capability grants separate from device identity. Protect persisted records with the platform-appropriate storage mechanism and avoid logging key material or authentication proofs.

## Validation

Build the project and test first pairing, reconnect, identity mismatch, corrupt/missing storage, permission denial, concurrent updates, explicit unpair, rotation, and service restart. Coordinate schema or identity changes with Android, Windows communication service, Linux daemon, and migration behavior.