# Windows host security primitives

## Purpose

This package contains Windows-specific identity and security support used by the communication service. It protects the host's identity, supports migration to the current pairing model, and provides security checks that depend on Windows facilities such as CNG and TPM-backed key storage.

## File guide

- **`FreshPairingMigration.cs`** — handles the host-side transition to the current fresh-pairing identity model. Migration must be explicit and deterministic: stale pins or old identity material must not be silently accepted as current trust.
- **`TetherSecurityAudit.cs`** — performs or coordinates host security-state checks used by the service. Keep findings tied to observable state and avoid treating an audit result as a substitute for runtime authorization.
- **`WindowsIdentity.cs`** — provides the Windows host identity representation and related identity operations. Stable identity must be derived from protected key material, not mutable display metadata.
- **`WindowsTpmCng.cs`** — integrates with Windows CNG and TPM-backed cryptographic facilities where supported. Preserve key isolation, provider selection, algorithm constraints, and clear failure behavior when hardware-backed operations are unavailable.

## Security invariants

Do not export private key material. Do not silently fall back from a required protected key to an unprotected software key. Distinguish unavailable hardware, corrupt key state, access denied, and invalid identity. Migration must not create a trust bypass or erase the only recovery path without an explicit documented operation.

## Validation

Test supported TPM/CNG configurations, software/hardware provider differences where allowed, missing provider, permission denial, corrupted key metadata, identity rotation, migration from prior state, and restart. Verify that Android pinning and host identity presentation remain compatible. Security changes require review of the trust store, pairing manager, transport validation, and recovery behavior together.