# Shared Tether constants

## Purpose

This directory contains constants that must remain consistent across multiple Tether host projects. Typical examples include protocol identifiers, capability names, event names, IPC identifiers, default values, and other stable values referenced by more than one component.

## Contract rules

A constant can be a compatibility contract even when it looks like a harmless string or integer. Changing a protocol version, message identifier, port, capability name, or serialized enum value can break Android, Windows, Linux, installers, and automation. Before changing a value, search all consumers and determine whether the change requires versioning or migration.

Avoid placing secrets, environment-specific paths, or developer-specific defaults here. Keep platform-specific values in the owning platform project unless they are genuinely shared.

## Validation

Build all consumers and run tests that assert protocol and configuration compatibility. For wire-visible values, verify the Android and host implementations together. Update this README when a new category of shared constant is introduced.