# v2.0.0 Priority 1 Security Release Gates

This document records the implementation state of the Priority 1 security work. It is deliberately conservative: a code path, a passing unit test, and a production-provisioned cryptographic system are different completion states.

## Current implementation

| Area | Current state | Release status |
|---|---|---|
| Hybrid application session | X25519 + ML-KEM-1024 key establishment, HKDF-SHA-512, AES-256-GCM frames, and mandatory ML-DSA-87 identity proofs | Implemented at the application layer; TLS certificate authentication remains ECDSA |
| Cross-platform transcript | Android and .NET now require the 1,568-byte ML-KEM-1024 ciphertext; both test suites share a fixed byte-level SHA-512 golden vector | Implemented; CI verification required |
| Host ML-DSA seed lifetime | Windows and Linux retain wrapped/sealed seed envelopes and unseal temporary copies per signature; Android decrypts its StrongBox-wrapped seed per signature | Improved, not hardware-isolated; cryptographic library internals may hold transient copies |
| Windows TPM at-rest envelopes | AES-256-GCM data keys are wrapped with a non-exportable TPM-backed RSA-2048 key using RSA-OAEP-SHA-256 | Not post-quantum; replacement with a supported TPM-resident symmetric sealing design remains a release blocker |
| Android StrongBox & Remote Attestation | Key generation requests StrongBox and checks hardware security level; server-issued 32-byte single-use `ATTESTATION_CHALLENGE` / `ATTESTATION_RESPONSE` verifies Google Hardware Attestation Root CAs, `KeyDescription` (`1.3.6.1.4.1.11129.2.1.17`) StrongBox security level, locked bootloader / verified boot, and `com.tether.phone` signing digest | Implemented in code and unit-tested with synthetic chains; physical StrongBox device verification and online CRL/revocation-list fetching on air-gapped LANs remain external/hardware gates |
| Update manifest signatures | ML-DSA-65 signing primitive and strict raw-signature verification are implemented and regression-tested | Not production-enabled: the pinned ML-DSA-65 public key is intentionally empty; legacy ECDSA verification remains for existing releases |
| Release-key custody and rotation | No production ML-DSA-65 release key or rotation ceremony is configured | Blocked on approved offline/HSM custody, public-key pinning, release pipeline integration, and signed release artifacts |
| PQ TLS certificates | Application-layer PQ identity proofs and hybrid key establishment run after TLS | Not implemented in the TLS certificate layer; TLS 1.3 certificate authentication remains ECDSA |
| SLH-DSA | Not integrated | Deliberately not selected for v2.0.0; see decision below |

## SLH-DSA decision for v2.0.0

Do not add a second SLH-DSA signature to every pairing, reconnect, file-transfer proof, or update manifest in this release. Tether's current device identity protocol uses ML-DSA-87, while the planned update-manifest verifier targets ML-DSA-65. A second signature algorithm would add another persistent key lifecycle, wire-format/versioning requirements, platform implementations, and substantially larger signatures before the ML-DSA-65 release-key lifecycle is even provisioned.

This is a scope decision, not a claim that SLH-DSA is implemented or that the existing signatures are a two-algorithm hybrid. Reconsider algorithm diversity only with a concrete interoperability and threat-model requirement, and introduce it through a versioned protocol migration.

## Required closure criteria

1. Replace RSA-OAEP wrapping for Windows secrets with a hardware-backed, quantum-resistant envelope whose provider support and failure behavior are tested on real supported TPM hardware. Do not silently fall back to software or classical wrapping.
2. Provision the ML-DSA-65 release key outside the repository, pin its public key, define current/next key rotation and revocation, and integrate raw detached-signature generation into the protected release pipeline. Only then disable legacy ECDSA manifest acceptance for new release channels.
3. Implement Android server-issued attestation challenges, transmit the complete attestation chain, and verify it on the server against maintained trust anchors and revocation status. Reject stale challenges, unsupported roots, and unverifiable chains.
4. Select and validate a TLS stack/protocol that supports PQ certificate authentication, or keep the current architecture explicitly described as a PQ-authenticated application channel over classical TLS. Do not label the TLS certificate layer post-quantum until it is.
5. Move ML-DSA signing into a hardware-backed signer when supported hardware can perform the algorithm. Until then, describe seed wrapping and per-operation unsealing accurately; do not claim the signing operation is hardware-isolated.
6. Run the full Windows, Linux, ARM64, Android, and CodeQL matrix on the final branch head. Hardware-specific checks additionally require physical-device testing; hosted CI cannot establish TPM/StrongBox behavior.

## Non-negotiable invariants

- No unsigned update manifests.
- No remote-provided public key may become a trust anchor.
- No downgrade from ML-KEM-1024 or ML-DSA identity proofs to classical-only application authentication.
- No software fallback when required hardware protection is unavailable.
- No release claim of “fully post-quantum TLS” while TLS certificate authentication remains ECDSA.
- No release gate is considered closed solely because CI is green; external key custody and hardware verification must also be complete.
