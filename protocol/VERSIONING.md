# Protocol Versioning

## Authoritative version

- Wire protocol version: `3.0` (`Tether.Shared.Protocol.ProtocolVersion.Current`)
- mDNS TXT attribute `v`: `3.0`
- PAKE protocol identifier: `JPAKE-v1`
- PAKE auth-key domain: `TETHER-PAIRING-JPAKE-v5-CNSA2-MLKEM1024-MLDSA87`

## Negotiation policy

Inbound `HANDSHAKE_INIT.version` must equal `3.0`. Any other value, including
empty strings or legacy `2.0`, is rejected before session authentication.

## Evolution rules

1. Wire changes are additive first: new fields must be optional with safe defaults.
2. Removals require a documented deprecation window before incrementing the major version.
3. All three implementations (Windows, Linux, Android) must reference the same
   version constant and pass `protocol/test-vectors/`.
