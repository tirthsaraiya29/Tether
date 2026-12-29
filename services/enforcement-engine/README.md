# Tether enforcement engine

## Purpose

This project contains host-side enforcement logic used to decide whether a requested operation is permitted and to apply the corresponding policy. It exists so security decisions are not delegated to the phone UI or inferred from a device being paired. Treat every request as untrusted until the host has checked peer identity, capability grant, session state, and operation-specific policy.

## Integration

The communication service is the entry point for remote requests. Shared DTOs define the request/response contract. The enforcement engine evaluates the policy and returns a decision that the relevant capability handler must respect. Keep policy evaluation separate from the mechanism that performs an OS action so a handler cannot accidentally bypass the decision path.

## Security requirements

Fail closed when required policy state is missing, malformed, stale, or unavailable. Make denial reasons actionable without exposing secrets or internal sensitive state. Avoid policy rules that depend on mutable display names or network addresses. Preserve explicit capability boundaries and do not treat successful pairing as permission for every operation.

## Validation

Test allow, deny, missing policy, malformed request, stale session, wrong peer, revoked capability, concurrent updates, and service restart. Verify that no handler can execute a protected action after a denial or policy failure. Keep this README aligned with the enforcement project and its callers.