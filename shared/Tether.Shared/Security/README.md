# Shared security contracts

## Purpose

This directory contains security-related models, interfaces, and primitives that can be shared by multiple Tether host components. It should define common contracts without absorbing platform-specific key storage, operating-system authentication, or privileged execution details.

## Security design rules

Keep identity, trust, authorization, capability grants, and session state separate. A shared security type should make those distinctions explicit. Do not expose private key material or credentials through general-purpose DTOs. Avoid boolean flags whose meaning is ambiguous, and prefer types that distinguish unavailable, invalid, untrusted, denied, and verified states.

Platform-specific providers may implement the shared interface differently, but their externally observable security guarantees must remain compatible. A shared interface must not force Linux to pretend it has Windows TPM/CNG behavior or Android to bypass Keystore constraints.

## Validation

Add tests for invalid and missing material, incorrect peer identity, stale proofs, denied operations, and provider failure. Build all implementations and consumers after changing a shared security contract. Obtain security review for cryptographic or trust-model changes and update this README when new security abstractions are introduced.