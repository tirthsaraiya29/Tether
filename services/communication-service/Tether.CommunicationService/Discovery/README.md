# Windows host discovery

## Purpose

This directory implements how the Windows host makes itself discoverable to nearby Tether phone clients. Discovery helps a phone find a candidate host on the local network; it is deliberately not an authentication or authorization mechanism. Any data received during discovery must be treated as untrusted until the protected control connection and pairing/trust checks complete.

## File guide

- **`DiscoveryRateLimiter.cs`** — limits discovery request handling to reduce resource exhaustion and noisy network probing. Preserve per-source or equivalent throttling semantics, bounded state, expiry, and safe behavior when addresses or request metadata are malformed.
- **`MdnsAdvertiser.cs`** — advertises the host through DNS-SD/mDNS using the Tether service type. Advertised metadata should be minimal and must not contain secrets or sensitive machine details. Advertisement availability must not be presented as proof that the host is reachable or trusted.
- **`UdpDiscovery.cs`** — implements the UDP discovery exchange used by the phone to locate hosts on the local network. Validate packet structure and lengths, avoid unbounded allocations, and ensure replies do not expose more host information than the protocol requires.

## Integration

The Android companion consumes discovery results and then establishes the control connection through the transport layer. Discovery and transport are separate: mDNS or UDP may fail because of client isolation, firewall policy, VPN routing, subnet boundaries, or hotspot behavior even while direct connectivity is possible. Conversely, a discovery response does not establish a secure session.

## Validation and change impact

Test valid discovery, malformed datagrams, oversized packets, repeated requests, rate-limit expiry, multiple network interfaces, interface changes, host restart, and firewall-blocked conditions. Confirm that discovery remains responsive without allowing unauthenticated requests to trigger privileged host actions. If the service type, advertised fields, UDP port, or packet format changes, update the Android discovery implementation and protocol documentation in the same change.