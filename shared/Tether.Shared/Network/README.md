# Shared network primitives

## Purpose

This directory contains network-related types or helpers reused by Tether host projects. Shared network code should capture common protocol mechanics and definitions while leaving platform-specific socket, certificate, and service lifecycle behavior in the owning Windows or Linux implementation.

## Protocol safety

Network data is untrusted even when received over TLS. Keep framing explicit, enforce payload and collection limits, handle partial reads/writes, and use bounded timeouts. Do not confuse network reachability with device trust or capability authorization. Avoid adding shared abstractions that hide important differences between Windows and Linux transport behavior.

## Compatibility

A change to a shared frame, endpoint, protocol constant, or serialization helper can affect Android, Windows, and Linux. Review every consumer and keep version negotiation and rejection behavior explicit.

## Validation

Test malformed and oversized data, partial frames, cancellation, timeouts, disconnects, concurrent clients, and serialization compatibility. Build all consuming host projects and coordinate wire-visible changes with the Android client. Update this README when shared network primitives are added or removed.