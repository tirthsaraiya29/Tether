# Tether Local Network Connection & Security Architecture

This document describes the peer-to-peer local network architecture for Tether across Windows and Android, hardened with TLS 1.3, hardware-backed AndroidKeyStore / Windows Certificate Store identity, Out-of-Band 6-digit PIN J-PAKE (RFC 8236) pairing, persistent logical device management, capability-based authorization, and strict protocol framing.

---

## 1. Overview & Security Philosophy

Tether operates as a direct peer-to-peer system on local area networks (LAN) without requiring central cloud servers, internet connectivity, or manual network reconfigurations (e.g., port forwarding or static IP setup).

> **Core Security Principle:** The local network is treated as completely untrusted and hostile.

Being on the same Wi-Fi network grants **zero trust**. All authentication and authorization rely on cryptographic asymmetric key identity, explicit human 6-digit PIN authorization, and TLS 1.3 transport security.

---

## 2. Discovery Layer

- **Service Type:** `_tether._tcp.local.`
- **Implementation:** Native Android `NsdManager` and Windows `Makaretu.Dns` mDNS / DNS-SD.
- **Untrusted Discovery Metadata (TXT Records):**
  - `v`: Protocol version (`"3.0"`)
  - `id`: Long-lived device SHA-256 identity fingerprint
  - `name`: Display name (e.g., `Tether-Android-Pixel`)
  - `caps`: Capability string (`CLIPBOARD,FILES,NOTIFICATIONS,MEDIA,TERMINAL,POWER_ELEVATED`)

The Windows service starts mDNS advertisement automatically at service startup; no user-facing opt-in toggle currently exists. Discovery packets carry no secrets. An attacker observing or spoofing mDNS can at most advertise an endpoint; they cannot authenticate or obtain session control.

---

## 3. Secure Transport Layer & Certificate Pinning

- **Protocol:** TLS 1.3 direct TCP connection on port `37123`.
- **Windows Engine:** .NET 10 `SslStream` backed by Windows Schannel / CNG.
- **Android Engine:** Android platform `SSLSocket` / Conscrypt with `TetherTransportTrustManager`.
- **Certificate Pinning & Identity Validation:**
  - `TetherTransportTrustManager` enforces strict cryptographic pinning on all TLS connections: verifying against locally stored pinned identity keys for persistent paired connections, or against mDNS/UDP-announced identity fingerprints for initial pairing. Certificate chains are strictly validated for non-empty chains, validity periods, end-entity identity (non-CA) leaf status, and valid EC/ECDSA public keys. Accepting an unpinned certificate at the TLS layer during first-contact pairing allows the handshake to proceed to the interactive PIN pairing protocol; TLS layer acceptance does NOT authenticate the peer, and pairing requires successful PIN interactive authentication and mutual cryptographic proof before persisting identity trust. Storage or decryption errors in stored pins fail closed (`PinnedKeyResult.Corrupted`).
  - `FileTransferClient` / `RemoteDesktopScreen` enforce OkHttp `CertificatePinner` and `TetherPinnedTrustManager` for HTTPS file transfer and MJPEG desktop streaming on port `37124`.
  - `network_security_config.xml` restricts base system trust anchors to system CAs only (`<certificates src="system" />`), preventing user-installed CA MITM on standard HTTPS connections.
- **Cipher Suites:** Enforces TLS 1.3 cipher suites (`TLS_AES_128_GCM_SHA256`, `TLS_AES_256_GCM_SHA384`, `TLS_CHACHA20_POLY1805_SHA256`). Disables weak/obsolete TLS versions.
- **Application-layer hybrid session protection:** The handshake requires both X25519 and ML-KEM-1024. The client encapsulation/decapsulation path and Windows/Linux host derive session keys using HKDF-SHA-512 with a versioned context; application frames use AES-256-GCM and strict per-direction sequence counters. A missing or invalid hybrid KEM response is rejected rather than downgraded.
- **Post-quantum boundary:** Pairing/reconnect transcripts, biometric unlock identity proofs, and file-transfer client proofs require FIPS 204 ML-DSA-87; hybrid application key establishment requires X25519 + ML-KEM-1024. TLS 1.3 certificate authentication remains classical ECDSA. Biometric unlock requires a StrongBox-backed ECDSA user-presence proof plus an ML-DSA-87 identity proof. ML-DSA signing seeds are wrapped by TPM 2.0/StrongBox but are unwrapped into application memory for signing, and the ML-KEM ephemeral private key remains in process memory. Android Key Attestation (`AndroidKeyAttestation`) and server-side chain verification (`AndroidAttestationVerifier`) are implemented; PQ TLS authentication and hardware-isolated ML-DSA signing remain outstanding.

---

## 4. Device Identity & Persistent Trust Storage

- **Windows Identity:** Self-signed ECDSA P-256 X.509 certificate stored in `LocalMachine\My` certificate store. Private key is machine-bound and non-exportable.
- **Windows Trust Store:** `C:\ProgramData\Tether\trust.json` protected by NTFS Access Control Lists (ACLs) restricted to `NT AUTHORITY\SYSTEM` and `BUILTIN\Administrators`.
- **Android Identity:** StrongBox-required EC key pair (`secp256r1`) generated in `AndroidKeyStore` (`TetherIdentityKey_v3`). The v2.0.0 migration replaces the previous identity, unlock and storage aliases and clears previous pinned-PC state, so affected devices must pair again. Devices without StrongBox support fail key provisioning.
- **Android Pinned Keys:** Pinned host keys encrypted using hardware AES-256 GCM key (`TetherStorageKey_v3`) in `AndroidKeyStore` and saved in application SharedPreferences.

---

## 5. Persistent Device vs Ephemeral Session Model

Tether cleanly separates persistent device identity from ephemeral network sockets:

- **`TetherDevice`**: Represents a logical peer (`DeviceId`, `DisplayName`, `TrustState`, `Capabilities`, `OnlineState`, `LastSeenUtc`, `CurrentSession`).
  - Restored from `TrustStore` on Windows service startup.
  - Survives Wi-Fi loss and system restarts.
- **`TetherSession`**: Represents a single active TCP/TLS 1.3 connection.
  - Handles frame reader/writer, `PING`/`PONG` keepalives, and packet routing.
  - Sockets dropping set `OnlineState = Disconnected` and `CurrentSession = null` on `TetherDevice` without losing device trust or requiring re-pairing.

---

## 6. Out-of-Band 6-Digit PIN PAKE Pairing Protocol

Pairing uses **J-PAKE** (Password-Authenticated Key Exchange by Juggling, RFC 8236) with the
human-entered 6-digit PIN, implemented by the maintained BouncyCastle J-PAKE code on both
Windows (.NET) and Android. A passive attacker who captures the full transcript cannot test PIN
guesses offline: the PIN is only a PAKE password and never appears in the transcript or in an
offline-verifiable proof. The PAKE keying material is bound to the pairing transcript, request
id, and both identity public keys, and is confirmed by round-3 MACs. The phone additionally
signs the derived authentication key with its pinned identity key, and Windows returns an HMAC
server proof.

```
Phone (Android)                                          Windows Service (CommunicationService)
      │──────────────── 1. HANDSHAKE_INIT (pake="JPAKE-v1") ──────────►│
      │                                                                │  [ PairingManager ]
      │                                                                │  - Generates 6-digit PIN
      │                                                                │  - Creates J-PAKE participant,
      │                                                                │    server round 1
      │◄──────────── 2. HANDSHAKE_RESPONSE (PAIRING_PENDING) ──────────│  (requestId, PK_Win,
      │                 pairingProtocol="JPAKE-v1", pakeRound1)         │   pakeRound1)
[ User enters PIN displayed on PC ]                                    │
      │──────────────── 3. PAIRING_PAKE_ROUND1 (client round 1) ──────►│
      │                                                                │  - Validates client round 1
      │                                                                │  - Creates server round 2
      │◄──────────── 4. PAIRING_PAKE_ROUND2 (server round 2) ──────────│
      │                                                                │
      │  [ Validate server round 2, derive keying material ]           │
      │──────────────── 5. PAIRING_PAKE_FINAL (round2, round3, sig) ──►│
      │                                                                │  - Validates round 3 MAC
      │                                                                │    (wrong PIN fails here, online)
      │                                                                │  - Verifies identity signature
      │                                                                │  - Promotes device to PAIRED
      │◄──────────── 6. PAIRING_COMPLETE (round3, server proof) ───────│
[ Verify server round 3 MAC and server proof ]                         │
[ Store PK_Win in AndroidKeyStore ]                                    │
      │◄──────────────── Authenticated Session Active ────────────────►│ (Commands, Keepalives)
```

- A wrong PIN fails the round-3 key-confirmation MAC, so guessing is only possible online and is
  bounded by the per-request attempt limit, per-source throttling, and pending-request caps.
- Pairing responses that do not advertise `JPAKE-v1` are rejected (no downgrade to the legacy
  PBKDF2 PIN proof).
- Already-paired devices continue to reconnect with the identity-key `HANDSHAKE_PROOF`; only new
  pairing exchanges use J-PAKE.

---

## 7. Protocol Framing & Keepalive Policy

### Framing
Every frame consists of:
1. **Length Prefix:** 4-byte big-endian integer specifying payload size.
2. **Payload Limit:** Maximum allowed frame size is **1 MB** (`1024 * 1024` bytes) to prevent buffer overflow and memory exhaustion attacks.
3. **Payload:** UTF-8 encoded JSON string containing `type`, `requestId`, `timestamp`, and command parameters.

### Heartbeat & Keepalive Policy
- **Zero Idle Disconnections**: Healthy connections remain open indefinitely.
- **Application Keepalive**: If no frame is received for 30 seconds, `PING` (`{"type":"PING"}`) is sent.
- **Dead Connection Detection**: If no `PONG` or frame is received within 15 seconds after `PING` (45s total silence), session is terminated.
- **TCP Socket Options**: Enabled with `TcpKeepAliveTime = 15s`, `TcpKeepAliveInterval = 5s`, `TcpKeepAliveRetryCount = 3`, and `NoDelay = true`.

---

## 8. Capability-Based Authorization

Commands are authorized against granted capabilities prior to execution:

| Capability Scope | Granted Actions / Commands                                  | Risk Level      |
| :--------------- | :---------------------------------------------------------- | :-------------- |
| `MEDIA`          | Volume adjustment, brightness, playback control, app mixer  | Low             |
| `CLIPBOARD`      | Read / write clipboard contents                             | Low             |
| `FILES`          | Direct HTTPS file transfer & Share-to-PC intent receiver    | Medium          |
| `NOTIFICATIONS`  | Notification mirror & dismissal                             | Medium          |
| `TERMINAL`       | Interactive CMD, PowerShell, WSL access                     | High            |
| `POWER_ELEVATED` | Shutdown, Reboot, Sleep, System Halt                        | High / Critical |

---

## 9. Threat Model Summary

| Threat Scenario                  | Mitigation Strategy                                                                                                                     |
| :------------------------------- | :-------------------------------------------------------------------------------------------------------------------------------------- |
| **Passive Wi-Fi Eavesdropping**  | Encrypted over TLS 1.3. Eavesdroppers see zero plaintext data or secrets.                                                               |
| **Active MITM Proxy Attack**     | Proofs incorporate public keys ($PK_{Phone}$ / $PK_{Win}$). Verification fails if MITM proxies TLS.                                     |
| **Offline PIN Brute-Force**      | J-PAKE (RFC 8236): the transcript contains no offline-verifiable PIN proof, so a captured exchange cannot be checked against PIN guesses. |
| **Online PIN Guessing**          | Wrong PIN fails the PAKE key-confirmation MAC. Windows limits failed attempts to 3 per request ID, throttles sources, and caps pending requests. |
| **Key Swap / Impersonation**     | Post-pairing key changes trigger `KEY_MISMATCH` alert and immediate fail-closed connection termination.                                 |
