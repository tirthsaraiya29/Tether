# Tether.EnforcementEngine project

## Purpose

This project contains the concrete implementation of Tether's host-side enforcement engine. It is the project-level implementation behind the enforcement subsystem documented in the parent directory. Its responsibility is to evaluate policy and produce decisions that host capability handlers must obey.

## Integration

The communication service supplies validated request context. Shared contracts define the request and decision types. The enforcement engine evaluates peer, session, capability, and operation context without taking over the platform-specific action itself. Keep policy evaluation separate from execution so a capability handler cannot bypass a denial by calling an OS API directly.

## Security requirements

Treat missing, malformed, stale, or inconsistent policy state as a failure, not an implicit allow. Avoid rules based on mutable device display names or network addresses. Keep denial messages useful for diagnostics but avoid exposing internal sensitive state to the phone. Do not log secrets or authentication proofs.

## Validation

Build the project and run the managed test suite. Cover allowed and denied operations, wrong peer, stale session, revoked capability, unavailable policy state, concurrent requests, and restart. Coordinate any public decision contract changes with the communication service and shared DTOs.