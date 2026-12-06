# v2.0.0 Priority 1 Security Release Gates

This document records the implementation state of the Priority 1 security work. It is deliberately conservative: a code path, a passing unit test, and a production-provisioned cryptographic system are different completion states.

## Current implementation

| Area | Current state | Release status |
|---|---|---|
| Hybrid application session | X25519 + ML-KEM-1024 key establishment, HKDF-SHA-512, AES-256-GCM frames, and mandatory ML-DSA-87 identity proofs | **CLOSED** (application layer; TLS 1.3 transport certificates remain classical ECDSA) |
| Cross-platform transcript | Android and .NET require the 1,568-byte ML-KEM-1024 ciphertext; both test suites share a fixed byte-level SHA-512 golden vector | **CLOSED** (verified in CI; physical Android–Windows pairing test remains hardware-dependent) |
| Persistent pairing throttling | `PairingThrottleStore` enforces per-source, per-device, and global budgets with SHA-256 integrity verification, fail-closed corruption handling, and admin recovery | **CLOSED** |
| Host ML-DSA seed lifetime | Windows and Linux retain wrapped/sealed seed envelopes and unseal temporary copies per signature; Android decrypts its StrongBox-wrapped seed per signature | **OPEN** (hardware-isolated ML-DSA signing not available in Windows TPM CNG / Android Keystore / Linux TPM2) |
| Windows TPM at-rest envelopes | AES-256-GCM data keys are wrapped with a non-exportable TPM-backed RSA-2048 key (`MicrosoftPlatformCryptoProvider`) with strict SYSTEM/Admin ACLs | **OPEN** (classical RSA-OAEP-SHA-256 wrapping; PQ-safe TPM symmetric sealing design + **HARDWARE VALIDATION REQUIRED**) |
| Android StrongBox & Remote Attestation | Android performs server-issued challenge, StrongBox key generation, certificate-chain transmission, and server verification after pairing/reconnect. Windows and Linux require attestation for sensitive operations by default. Production host builds embed the APK signing-certificate SHA-256 pin derived from the release keystore; hosts automatically retrieve and cache Google's official attestation status JSON, refreshing according to its HTTP cache policy. A cached status snapshot is accepted for at most 24 hours; if no fresh snapshot is available, verification fails closed. Legacy environment-variable overrides remain available for managed deployments, but normal users do not need to configure them. | **AUTOMATED POLICY PROVISIONING IMPLEMENTED; HARDWARE VALIDATION REQUIRED** (release pipeline must build host binaries with the trusted APK signer pin; physical StrongBox device verification remains external) |
| Update manifest signatures | ML-DSA-65 signing primitive and strict raw-signature verification are implemented and fail-closed when pinned; legacy ECDSA verification remains for existing releases | **EXTERNAL DEPENDENCY** (pinned ML-DSA-65 public key intentionally empty until offline/HSM release key is provisioned) |
| Release-key custody and rotation | Key rotation, revocation, and emergency recovery procedures documented in `SIGNING.md`; no production ML-DSA-65 release key provisioned | **EXTERNAL DEPENDENCY** (requires approved offline/HSM custody, public-key pinning, and release pipeline integration) |
| PQ TLS certificates | Application-layer PQ identity proofs and hybrid key establishment run after TLS | **OPEN** (TLS 1.3 certificate authentication remains classical ECDSA) |
| SLH-DSA | Not integrated | **CLOSED** (deliberately deferred for v2.0.0) |

The Android signer pin is the SHA-256 digest of the APK signing certificate's DER encoding (not the public-key/SPKI digest). The release pipeline derives it from the same PKCS#12 keystore used to sign both APK flavors and embeds it as assembly metadata in Windows and Linux host binaries. Release APK builds expose the same value as `BuildConfig.EXPECTED_SIGNING_CERT_SHA256`; the existing `EXPECTED_SIGNING_PUBLIC_KEY_SHA256` remains a separate local identity pin. Google's current CA1 attestation root is included alongside still-valid legacy trust anchors.

## SLH-DSA decision for v2.0.0

Do not add a second SLH-DSA signature to every pairing, reconnect, file-transfer proof, or update manifest in this release. Tether's current device identity protocol uses ML-DSA-87, while the planned update-manifest verifier targets ML-DSA-65. A second signature algorithm would add another persistent key lifecycle, wire-format/versioning requirements, platform implementations, and substantially larger signatures before the ML-DSA-65 release-key lifecycle is even provisioned.

This is a scope decision, not a claim that SLH-DSA is implemented or that the existing signatures are a two-algorithm hybrid. Reconsider algorithm diversity only with a concrete interoperability and threat-model requirement, and introduce it through a versioned protocol migration.

## Required closure criteria

1. Replace RSA-OAEP wrapping for Windows secrets with a hardware-backed, quantum-resistant envelope whose provider support and failure behavior are tested on real supported TPM hardware. Do not silently fall back to software or classical wrapping.
2. Provision the ML-DSA-65 release key outside the repository, pin its public key, define current/next key rotation and revocation, and integrate raw detached-signature generation into the protected release pipeline. Only then disable legacy ECDSA manifest acceptance for new release channels.
3. Ensure production host binaries are built by the trusted release pipeline so the Android APK signer pin is embedded, verify automatic retrieval/cache freshness for Google attestation revocation status, and validate the complete challenge/StrongBox certificate-chain flow on physical supported Android hardware. Reject stale status snapshots, stale challenges, unsupported roots, and unverifiable chains.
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
