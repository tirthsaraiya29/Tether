# Transport

## Framing

Implemented in `Tether.Shared.Transport.FrameCodec`.

- Length prefix: 4-byte signed big-endian integer.
- Minimum frame body: `1` byte.
- Maximum frame body: `1,048,576` bytes (`MaxFrameBytes = 1024 * 1024`).
- Frames with length `<= 0` or `> MaxFrameBytes`, or streams ending before all bytes arrive, return `null` (fail closed).

## Session limits (`SessionPolicy`)

- `MaxConcurrentSessions`: `16`
- `MaxSessionsPerIp`: `5`
- `MaxConnectionsPerMinutePerIp`: `60`
- `MaxTrackedIps`: `1024`
- `HandshakeTimeout`: `20` seconds
- `ProofTimeout`: `15` seconds

## Ports

- `37123` TCP (TLS 1.3): control channel
- `37124` TCP (TLS 1.3): file transfer
- `37124` UDP: LAN discovery
- `5353` UDP: mDNS (`_tether._tcp.`)
