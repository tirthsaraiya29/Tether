# Capabilities

Authoritative capability model: `Tether.Shared.Security.TetherCapabilities`.

- Wildcards (`"*"`) never grant permissions.
- Every sensitive action checks explicit capability membership on the authenticated device record.
- `capabilityVersion` is advertised in `HANDSHAKE_INIT` and `HANDSHAKE_RESPONSE` so hosts and Android agree on capability semantics.
- Legacy safe capabilities (`TrustConstants.LegacySafeCapabilities`): `MEDIA`, `NOTIFICATIONS`, `LOCK`.
