# Discovery

## Transports

- UDP port `37124` (`NetworkConstants.DiscoveryPort`): LAN probe and response.
- UDP multicast port `5353` (`NetworkConstants.MdnsPort`): DNS-SD service `_tether._tcp.`.

## mDNS TXT attributes

| Key | Value |
| --- | --- |
| `v` | `3.0` (`ProtocolVersion.Current`) |
| `id` | host device identifier |
| `name` | host display name |
| `caps` | comma-separated host capabilities |
| `pqc` | `"true"` or `"false"` |
| `os` | `"windows"` or `"linux"` |
| `ft_port` | file-transfer port (`37124`) |

## UDP probe validation

Enforced by `Tether.Shared.Discovery.DiscoveryPolicy`:

- Payload size: 10 to 1024 bytes.
- Source IP: private IPv4 (RFC 1918 or link-local `169.254/16`), IPv6 link-local (`fe80::/10`), or ULA (`fc00::/7`). Loopback rejected.
- Rate limit: 5 probes/sec per IP, 30 probes/sec global, 256 tracked sources (`DiscoveryRateLimiter`).
- `type`: must equal `"TETHER_DISCOVERY_PROBE"`.
- `deviceId` (optional): matches `^[a-zA-Z0-9_\-\.:]{1,128}$`.
- `tcpPort` (optional): must equal `37123`.

Interface enumeration and filtering remain platform-native via `INetworkInterfaceProvider`.
