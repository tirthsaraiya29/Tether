# Tether host event bus

## Purpose

This project provides internal event distribution between Tether host components. It allows subsystems to publish lifecycle and state changes without directly depending on every consumer. The event bus is an in-process coordination mechanism; it is not a network protocol and must not become a shortcut around authorization or validation.

## Contract expectations

Events should be typed, narrowly scoped, and explicit about their lifetime and ownership. Producers should publish facts that have actually occurred, not optimistic UI intentions. Consumers must handle duplicate, delayed, or unavailable notifications safely and should not assume that event delivery is durable unless the implementation explicitly guarantees it.

Avoid putting secrets, private keys, pairing codes, authentication proofs, or unnecessary personal data into event payloads. Events that trigger security-sensitive work must still pass through the appropriate policy and trust checks.

## Integration and lifecycle

The communication service and security engines may publish device, session, trust, panic, or recovery state changes. Subscribers must unsubscribe or dispose correctly during shutdown to avoid leaks and callbacks into disposed services. Keep event definitions synchronized with the shared contract layer when multiple projects consume them.

## Validation

Test subscriber registration/removal, multiple subscribers, handler exceptions, concurrent publish, shutdown during delivery, duplicate events, and ordering assumptions. Confirm that one faulty consumer cannot silently prevent unrelated consumers from receiving important state changes.