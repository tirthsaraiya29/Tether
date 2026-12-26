# Security Policy

## Supported Versions

Tether is currently under active development. Security fixes are prioritized for the latest development version.

| Version / Branch | Supported |
| --- | --- |
| Latest development branch (`v2.0.0`, pre-release) | ✅ |
| Older releases and unsupported builds | ❌ |

Security fixes are prioritized for the latest development version. Feature availability and platform coverage are documented in the corresponding release notes.

## Security Review Status

Tether undergoes continuing security review and automated analysis. Findings are tracked against the implementation, addressed through reviewed changes where appropriate, and covered by regression tests. This policy does not claim independent certification or that every possible issue has been eliminated.

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues or public discussions.**

If you discover a potential security vulnerability in Tether, please report it privately through GitHub's security reporting feature, if enabled for this repository. You may also contact the maintainer at **tirthsaraiya29@gmail.com** (the project's public security contact):

1. Open the [Tether repository](https://github.com/tirthsaraiya29/Tether).
2. Navigate to the **Security** tab.
3. Select **Report a vulnerability** under Private vulnerability reporting.
4. Include enough information to reproduce and assess the issue.

Please include, where applicable:

- The affected component (Android app, Windows service, Credential Provider, desktop UI, or communication protocol).
- The affected version, commit, branch, or build.
- A description of the vulnerability and its potential impact.
- Reproduction steps or a proof of concept.
- Any suggested mitigation or remediation.

### What to Expect

- **Acknowledgment:** I aim to acknowledge reports within 7 calendar days.
- **Assessment:** I will investigate the report and may request additional information to validate the finding.
- **Updates:** I aim to provide a status update within 14 calendar days of acknowledgment, with further updates as the investigation progresses.
- **Resolution:** If the vulnerability is confirmed, I will prioritize a fix based on its severity and impact.
- **Disclosure:** Coordinated disclosure will be preferred where practical, allowing time to investigate, develop a fix, and communicate relevant mitigations.

These are response targets, not guaranteed deadlines.

### Scope

Security reports may concern, among other things:

- Authentication, device pairing, authorization, and trust verification.
- TLS configuration, certificate validation, and communication security.
- Command execution and privilege boundaries between Windows components.
- Windows Credential Provider and lock/unlock workflows.
- Android Keystore usage and key management.
- IPC, named pipes, session boundaries, and local privilege escalation.
- File transfers, input handling, replay attacks, and denial-of-service vulnerabilities.

Please test only systems you own or have explicit permission to assess. Avoid accessing other people's data, disrupting services, or conducting destructive testing.

### Out of Scope

The following are generally outside the scope of a security report unless they demonstrate a concrete security impact:

- Vulnerabilities affecting unsupported or substantially outdated builds.
- Issues requiring an already-compromised device or administrator-level access, without a meaningful additional security impact.
- Theoretical concerns without a reproducible attack scenario.
- General feature requests, usability issues, or non-security bugs.

Reports outside these categories may still be considered at the maintainer's discretion.

### Safe Harbor

Good-faith security research conducted within the boundaries described above is welcome. Do not intentionally compromise systems, access or modify data that does not belong to you, or disrupt services. Stop testing and report the issue if you encounter sensitive data.

This policy does not grant permission to test systems you do not own or control, and it does not override applicable laws or third-party policies.

---

## Security Architecture & Technical Controls

Tether enforces defense-in-depth across the Android companion app, Windows service, and Linux daemon:

### 1. Cryptographic Authentication & Proof of Possession
* **Handshake & Reconnect:** Every session reconnection requires mutual proof of possession. The daemon issues a fresh 32-byte cryptographically random `serverNonce`. The client proves possession of its pinned ECDSA P-256 transport identity and its ML-DSA-87 identity over the canonical PQ handshake transcript. Public keys or fingerprints alone are never accepted as proof of identity. TLS certificate authentication itself remains classical ECDSA.
* **Pairing Protocol:** First-time pairing uses a six-digit, cryptographically generated PIN shown through the local interactive desktop pairing prompt. Windows and Linux require the versioned J-PAKE exchange (`JPAKE-v1`) and mutual key confirmation before a device can be trusted. The PIN is not transmitted as a verifier or included in the pairing transcript; it remains only in short-lived in-memory pending-pairing state and is discarded when the request completes, is cancelled, reaches its three-failure limit, or expires. Pairing requests expire after 120 seconds, failed attempts per request are limited to three, and per-source pairing failures are tracked persistently (`pairing_throttle.json`) with escalating cooldowns that survive service/daemon restarts without permanent lockout. Legacy PIN-proof and downgrade paths are rejected.

### 2. Privilege Dropping & Session Isolation
* **Windows Remote Shells:** When the interactive helper runs elevated for input injection across UIPI boundaries, remote terminal sessions (`powershell.exe`, `cmd.exe`) explicitly drop privileges using `CreateProcessWithTokenW` to run under the interactive user's medium-integrity token.
* **Linux Remote Shells:** When the Linux daemon executes as root, remote terminal sessions drop root privileges using `su -l <user>` or `runuser -u <user>` to execute strictly under the active unprivileged console user's UID/GID resolved from `loginctl`. Process arguments are constructed with `ProcessStartInfo.ArgumentList` to eliminate shell string injection.
* **Linux Input & Sandboxing:** Input injection is isolated to a dedicated `tether` group (`0660` on `/dev/uinput`). The daemon runs with `ProtectSystem=full`, `ProtectHome=no`, `PrivateTmp=true` (with `BindReadOnlyPaths=-/tmp/.X11-unix` for X11 desktop session tools), `ProtectKernelTunables=true`, and explicit `ReadWritePaths=/var/lib/tether /run/tether /var/log/tether /home`. Home-directory access is intentionally retained for file-transfer operations; this is not read-only home isolation.

### 3. Native PAM Module Hardening (`pam_tether`)
* Framed I/O loops (`write_all` and `read_all`) prevent partial read/write desynchronization.
* `parse_auth_status` performs strict JSON status validation, preventing status substring injection attacks.
* Socket caller identity is verified via `SO_PEERCRED`, requiring the authentication server to be root (UID 0).
* JSON strings (such as usernames) are strictly escaped with `json_escape_string`.

### 4. File Transfer Boundary & Token Binding
* File transfer tokens are bound to device fingerprints, expire after a bounded lifetime (15 minutes on Linux; the Windows service currently issues 60-minute tokens), and support explicit revocation. Every remote HTTP request requires an ML-DSA-87 signature over a domain-separated, length-prefixed transcript binding the token, timestamp, pinned host SPKI, HTTP method, exact raw request target including query, and SHA-512 body digest. Control bodies are re-hashed by middleware before dispatch; upload endpoints independently verify the signed file digest against streamed bytes before committing. A bounded replay cache rejects reused proofs.
* Path boundary validation uses native libc `realpath` and .NET link target resolution, verifying that both target files and parent directories reside strictly within authorized roots.
* Direct uploads use atomic promotion from unprivileged temporary sidecars (`0600`) to prevent symlink and TOCTOU races.

### 5. Capability-Based Authorization
* All command execution and packet routing strictly enforce explicit, non-inheriting capability permissions (`MEDIA`, `NOTIFICATIONS`, `LOCK`, `FILES`, `INPUT`, `TERMINAL`, `APP_LAUNCH`, `APP_MANAGEMENT`, `POWER_ELEVATED`, and `LINUX_ADMIN` on Linux / `WINDOWS_ADMIN` on Windows). Wildcards and cross-OS admin aliases are rejected, and commands submitted without required capabilities or valid remote attestation are rejected with immediate failure responses.

## Windows credential vault and audit events

The v2.0.0 Windows account-password vault requires an elevated Tether Desktop UI for machine-key provisioning and registry writes. It uses a dedicated non-exportable RSA-2048 machine key created through the Microsoft Platform Crypto Provider and held by TPM 2.0. Each saved password is encrypted with a fresh AES-256-GCM data key; the data key is wrapped with RSA-OAEP-SHA256. The Credential Provider unwraps it only while constructing Windows logon serialization. There is no DPAPI or plaintext fallback; existing DPAPI password blobs must be re-saved. The fallback-authentication verifier is a salted PBKDF2-HMAC-SHA-512 verifier wrapped by its own TPM 2.0 key. The paired-device trust store is encrypted and wrapped by TPM 2.0, with restrictive filesystem ACLs; legacy plaintext/DPAPI files are migration inputs only.

At service startup, Tether first verifies the protected ACL on the active `HKLM\SOFTWARE\Tether\CredentialProvider\Secrets` vault, then removes the obsolete machine-scope `HKLM\SOFTWARE\Tether\Secrets` key after restricting its ACL. Contents of that obsolete key are not migrated. When legacy password or fallback-verifier values are found, the service logs a warning: treat any account password stored there as potentially exposed, rotate the affected Windows account password, and save credentials again through Tether Vault Settings. The active TPM-backed credential-provider vault is retained. **Post-quantum caveat:** these Windows TPM envelopes currently use RSA-OAEP-SHA-256 to wrap AES data keys. This is hardware-backed but not post-quantum; a future quantum attacker able to break RSA could recover archived wrapped keys. A TPM-resident symmetric sealing/HMAC design or equivalent PQ-safe hardware envelope is still required.

### Hybrid application-session cryptography

The v2.0.0 handshake rejects clients that omit either X25519 or ML-KEM-1024 material. Windows and Linux perform both key-establishment operations; the client decapsulates the ML-KEM ciphertext and derives matching session keys. HKDF-SHA-512 combines the X25519 and ML-KEM shared secrets with versioned domain separation. Pairing/reconnect transcripts, biometric unlock identity proofs, and remote file-transfer client proofs require FIPS 204 ML-DSA-87 signatures; missing PQC keys or signatures are rejected. File-transfer proofs bind the method, exact raw target, and SHA-512 content digest, not merely a bearer token and timestamp. Application frames use AES-256-GCM with per-direction sequence counters. AES-256-GCM is intentionally retained: ML-KEM/ML-DSA are public-key algorithms, not bulk symmetric ciphers; AES-256 provides a conservative post-quantum symmetric security margin when its key is established by the hybrid KEM. There is no classical-only application-frame or file-proof fallback.

The channel is not yet post-quantum end-to-end. TLS 1.3 certificate authentication remains classical ECDSA, and biometric unlock requires both a StrongBox-backed ECDSA proof (user-presence gate) and an ML-DSA-87 identity proof. Pairing/reconnect authentication and file-transfer client proofs now require ML-DSA-87; file-transfer signatures bind method, exact raw target and content digest. Hybrid session establishment requires X25519 + ML-KEM-1024. The ML-KEM ephemeral private key and ML-DSA signing seed are processed in application memory. Windows and Linux retain only the TPM-wrapped/sealed ML-DSA seed envelope in the long-lived identity object and unseal a temporary seed copy for each signature operation, then zero that temporary buffer. Android wraps its persistent ML-DSA seed with a StrongBox-backed AES key and decrypts it for signing. Bouncy Castle signing internals may create additional transient copies; neither platform performs ML-DSA signing inside the hardware module. Android now checks Android 12+ KeyInfo securityLevel for StrongBox and requires hardware-backed keys on older supported versions; no TEE/software generation fallback is allowed. Windows reuses identity certificates only when the private key is non-exportable and provided by the Microsoft Platform Crypto Provider. Linux secret sealing requires a successful TPM 2.0 systemd-creds self-test. Android Key Attestation and server-side verification are implemented; PQ-safe Windows secret wrapping (current TPM envelopes use classical RSA-OAEP), PQ TLS certificate authentication, and hardware-isolated ML-DSA-87 signing remain outstanding. The updater has an ML-DSA-65 manifest verification implementation, but its production public key is not provisioned; release signing and key rotation remain outstanding. The updater still requires the pinned ECDSA P-256 detached manifest signature until a new PQ release-signing key is provisioned and rotated safely. Do not market this as a fully post-quantum TLS channel or claim that ML-DSA private-key operations never enter application memory.

TPM-backed at-rest protection does not make a running, fully compromised Windows host safe: an attacker with effective SYSTEM-level execution may be able to invoke the credential-use path or inspect process memory while the password is in use. Keep independent Windows sign-in and recovery methods available.

When hosted as a Windows service, Tether writes sanitized security audit events to the Windows Application log using source `TetherCommService` (and on Linux via `LinuxSecurityAudit` to journald/syslog). Event IDs 6100–6104 cover pairing and trust changes, 6201–6204 cover unlock/authentication outcomes and remote attestation failures, and 6301–6302 cover panic lockdown transitions. Records contain bounded identifiers and reason codes only. Passwords, fallback PINs, pairing PINs, private keys, tokens, signatures, challenges, and raw frames are excluded. Event logs are an audit/monitoring output, never an authorization database or state handler; retention and forwarding are controlled by the host administrator.
