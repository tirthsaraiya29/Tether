# Managed Tether test project

## Purpose

This project contains managed .NET tests for Tether's shared contracts and host-side service behavior. It should protect protocol compatibility, state transitions, security decisions, and failure handling without requiring every test to launch a real operating-system service.

## Test scope

Use focused unit tests for DTO serialization, frame parsing, pairing state, replay protection, trust-store behavior, capability authorization, session lifecycle, file-transfer validation, and recovery logic. Use integration tests when interactions between components are the behavior under test. Avoid tests that simply assert private implementation details or depend on timing without synchronization.

## Security coverage

Negative cases are first-class. Include malformed and oversized input, wrong peer identity, expired or replayed proofs, revoked capabilities, permission denial, interrupted operations, concurrent requests, and corrupted persistence. Tests must not weaken production checks or embed real secrets to make setup easier.

## Validation

Run the managed test project on the appropriate .NET SDK and include it in cross-platform CI. For shared protocol or DTO changes, verify serialization compatibility with Android and Linux implementations. For platform-specific APIs, use adapters/mocks and supplement with platform integration tests rather than claiming full coverage from mocks.