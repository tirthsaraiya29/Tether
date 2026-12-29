# Tether.EventBus project

## Purpose

This project implements the host-side event bus used to distribute typed state and lifecycle events between Tether components. It is an internal coordination library, not a network transport and not an authorization mechanism.

## Event contract

Keep event payloads typed, minimal, and explicit about ownership and lifetime. Producers should publish confirmed facts rather than optimistic requests. Consumers should tolerate duplicate or delayed delivery unless the implementation guarantees stronger ordering or delivery semantics. Do not put credentials, private keys, pairing codes, or authentication proofs into event payloads.

## Lifecycle and failure behavior

Subscription and disposal must be deterministic. A disposed consumer must not receive callbacks, and a faulty subscriber should not prevent unrelated consumers from receiving important state changes. Avoid unbounded queues and synchronous callback chains that can deadlock service shutdown.

## Validation

Test subscribe/unsubscribe, multiple subscribers, duplicate events, concurrent publishers, handler exceptions, cancellation, and disposal during delivery. Build all projects that reference this library after changing event types or delivery semantics. Update this README when the public event contract changes.