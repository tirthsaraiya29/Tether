# Linux host discovery

## Purpose

This package makes the Linux daemon discoverable to Tether phone clients on the local network. Discovery is only a locator mechanism. It must never be used as evidence that a phone is paired, trusted, or authorized to perform a host operation.

## Integration

The daemon advertises the supported Tether service identity and responds to the defined discovery exchange. The Android companion consumes the result and then opens the protected control connection. Local network segmentation, VPNs, firewall rules, client isolation, and hotspot behavior can prevent discovery without implying that the host daemon is broken.

## Security and validation

Advertise only the minimum metadata needed for discovery. Validate datagram length and structure, rate-limit unauthenticated requests, and avoid unbounded allocation or expensive work in the discovery path. Never dispatch capability actions from a discovery packet.

Test multiple network interfaces, address changes, daemon restart, repeated probes, malformed/oversized datagrams, firewall blocking, client isolation, and stale advertisements. Any service-type, port, or packet-format change must be coordinated with Android and Windows and reflected in protocol documentation.