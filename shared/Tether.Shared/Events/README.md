# Shared event contracts

## Purpose

This directory defines event types shared by Tether host components. Events communicate state changes and lifecycle facts between producers and consumers without forcing every component to reference every other implementation.

## Contract expectations

An event should express a specific fact, carry only the fields consumers need, and make ownership/lifetime clear. Producers should publish confirmed state changes rather than requests that may later be denied. Consumers should handle duplicate, delayed, or missing events safely unless the event-bus implementation guarantees stronger semantics.

Do not put secrets, private keys, passwords, pairing codes, or authentication proofs in event payloads. An event is not an authorization token and must not be used to bypass the normal policy path.

## Validation

Test event construction, serialization where applicable, multiple consumers, duplicate delivery, and compatibility after field changes. Build all projects that publish or consume the event. Update this README when a new event family or delivery contract is added.