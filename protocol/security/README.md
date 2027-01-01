# Security

## Control plane

- TLS 1.3 over TCP port `37123`.
- Client certificate must be bound to the advertised `publicKey` SPKI (`TlsClientCertificateBinding`).
- Mandatory hybrid key establishment: X25519 + ML-KEM-1024 (`HybridKemTransport`).
- Post-quantum identity signatures: ML-DSA-87 (`MlDsa87Signature`, `PqcHandshakeTranscript`).

## Replay protection

Implemented in `Tether.Shared.Security.ReplayGuard`:

- Max tracked requests: `2048`
- Default freshness window: `5 minutes` (plus 30-second retention padding)
- Request IDs: non-empty, up to 64 characters matching `[A-Za-z0-9\-_.]`

## Trust persistence boundary

Trust record contracts (`ITrustedDeviceRecord`, `FingerprintUtils`, `TrustConstants`) live in `Tether.Shared.Authorization`.
Key/secret storage remains platform-native:

- Windows: DPAPI + TPM 2.0 CNG wrapping + ACLs (`TrustStore`).
- Linux: TPM 2.0 sealing (`systemd-creds`) + POSIX private permissions + trust profile tag (`LinuxTrustStore`).
