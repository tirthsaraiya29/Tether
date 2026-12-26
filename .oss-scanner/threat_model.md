# Tether threat model for Anthropic OSS Scanner

## Project and security purpose
Tether is a local-first Android companion and Linux/Windows workstation trust, authentication, locking, and remote-control system. Defects can cross device-trust boundaries, expose workstation sessions, permit unauthorized command execution, or undermine local authentication. The repository contains an Android client, Linux daemon and native PAM module, Windows services and Credential Provider, shared protocol/cryptographic code, installers, and tests.

Focus on vulnerabilities in Tether-owned code and security boundaries. A clean scan is not certification or proof that every platform is secure.

## Assets
- Paired-device identity, trust state, private keys, and key-wrapping material.
- Authentication/unlock grants, challenges, pairing PIN state, replay state, and authorization capabilities.
- Windows account credential material and TPM-backed vault metadata.
- Android StrongBox-backed keys and device-integrity state.
- Linux daemon privileges, PAM decisions, session identity, and /dev/uinput access.
- TLS/application-session keys, encrypted frames, signed file-transfer requests, and transferred files.
- User files and workstation sessions reachable through terminal, file transfer, input, lock, and administrative capabilities.
- Security audit records and update/release trust anchors.

## Trust boundaries and untrusted inputs
1. Android-to-workstation network: peers share an untrusted local Wi-Fi/LAN. Treat discovery records, connection metadata, frames, pairing requests, timestamps, signatures, and decoded fields as attacker-controlled until authenticated.
2. Pairing and identity: examine downgrade, replay, race, PIN brute force, stale trust, identity substitution, and transcript-binding failures.
3. Privilege boundary: elevated Linux daemon/Windows service interact with user sessions. Treat IPC requests, commands, paths, usernames, session identifiers, and capabilities as untrusted.
4. PAM: module input, local socket messages, daemon responses, caller credentials, JSON, and partial reads/writes must be strictly framed and validated. Authentication must fail closed.
5. Filesystem: remote file operations cross user-controlled paths, symlinks, mount points, temporary files, and concurrent changes. Check canonicalization, containment, TOCTOU, atomic writes, permissions, and token binding.
6. Windows logon: Credential Provider serialization, service IPC, registry ACLs, TPM operations, and secure-desktop interactions are high-impact boundaries.
7. Android platform: lifecycle, intents, exported components, deep links, permissions, backup, local persistence, and keystore/StrongBox failures may be attacker-influenced.
8. Update/release: manifests, signatures, version metadata, downloaded artifacts, installer scripts, and signing-key provisioning must not permit downgrade, substitution, or unsigned execution.

## Cryptographic design facts and limitations
The application-session handshake requires hybrid X25519 + ML-KEM-1024 and derives session keys with HKDF-SHA-512. Application frames use AES-256-GCM. Pairing/reconnect and file-transfer client proofs use ML-DSA-87. File-transfer proofs bind token, timestamp, pinned host SPKI, HTTP method, exact request target, and SHA-512 content digest.

Do not report AES-256-GCM as a PQC defect merely because it is symmetric. Do not claim the entire channel is post-quantum: TLS 1.3 certificate authentication remains classical ECDSA P-256. Windows TPM envelopes currently use RSA-OAEP-SHA-256 for AES data-key wrapping. ML-DSA signing seeds are temporarily processed in application memory rather than signed inside TPM/StrongBox.

## High-value vulnerability classes
Prioritize reproducible authentication bypass, device impersonation, pairing takeover, trust-store corruption, replay/downgrade, authorization confusion, remote/local code execution, privilege escalation, credential/key disclosure, protocol flaws, path traversal/symlink/TOCTOU escape, arbitrary file access, insecure defaults, fail-open behavior, Android exported-component weaknesses, and update-integrity failures.

## Severity guidance
- Critical: unauthenticated remote workstation compromise, broad arbitrary code execution as SYSTEM/root, direct unauthenticated workstation-authentication bypass, or compromise enabling widespread takeover.
- High: practical authentication bypass, privilege escalation, cross-user access, sensitive credential/private-key disclosure, arbitrary protected-file access, or code execution with realistic paired/local attacker position.
- Medium: meaningful boundary weakness with substantial preconditions, limited unauthorized actions, or materially useful sensitive metadata disclosure.
- Low: defense-in-depth gaps without demonstrated direct compromise or low-impact information exposure.
- Informational: speculative concerns without concrete security impact.
Rate demonstrated exploitability and realistic attacker capability, not risky API presence alone. Issues requiring full administrator/root compromise are normally capped unless they add meaningful impact.

## Scope and exclusions
In scope: Tether-owned source, native modules, protocol handlers, service/daemon code, Android app, Windows Credential Provider/service/session helper, installers, update logic, security configuration, and tests. Do not attribute dependency vulnerabilities to Tether unless its integration creates a concrete exploitable weakness. Avoid duplicate root-cause findings across platforms. Do not report feature gaps, UI defects, performance issues, or unsupported-platform behavior without security impact.

Use synthetic credentials, test keys, and isolated fixtures only. Do not perform destructive actions, access unrelated data, or depend on external network access during the audit.

## Finding and patch expectations
Include affected file/symbol, attacker prerequisites, trust boundary, minimal reproduction, impact, severity rationale, and focused remediation. Prefer small patches that preserve safe compatibility; never introduce downgrade or fail-open fallback. Add regression tests and verify Windows/Linux parity where shared behavior is affected.
