# Linux remote-input integration

## Purpose

This package is the Linux host input boundary for Tether remote-input operations. It translates authenticated and authorized input events from the phone into input actions within the active Linux desktop session. Input injection is security-sensitive and must be scoped to the correct user and graphical session.

## Session constraints

Wayland and X11 have different input-control models. A privileged daemon must not assume it can inject input into any desktop simply because it runs as root. Use the supported compositor/session mechanism and preserve explicit user consent and permission requirements. When the active session is unavailable, locked, logged out, or no longer matches the target session, stop input delivery.

## Security requirements

Validate event type, key/button identifiers, coordinates, ranges, and rate. Reject malformed or oversized sequences. Bind input to the active authorized session and ensure that disconnect or revocation immediately stops queued input. Do not allow the phone to select arbitrary process/window targets unless the feature contract explicitly supports and validates that behavior.

## Validation

Test supported Wayland and X11 paths separately, portal or permission denial, session switch, screen lock, logout, compositor restart, invalid key/button codes, high-rate input, stale session IDs, and abrupt phone disconnect. Verify that queued events are discarded after session authorization ends.