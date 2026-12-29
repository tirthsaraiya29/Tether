# Tether developer and operator tools

## Purpose

This directory contains command-line utilities that support Tether development and host operation. These tools are distinct from the Android app, Windows desktop UI, communication services, and installer. They should expose a narrow, understandable interface and reuse shared contracts where appropriate rather than reimplementing protocol or trust rules.

## Tool layout

- **tetherctl/** — command-line control and administration interface for supported Tether host operations. It should provide clear command parsing, useful status output, and explicit errors when the daemon or service is unavailable.
- **tether-greeter/** — Linux greeter/session-facing integration used by the supported Tether sign-in or unlock workflow. Its behavior is security-sensitive and must preserve ordinary system authentication and recovery routes.

## Operational boundaries

A CLI command is a user request, not authorization. The host service or daemon must validate peer identity, capability, policy, and privilege before executing sensitive work. Avoid putting credentials in command-line arguments because process listings and shell history can expose them. Do not print private keys, pairing proofs, or tokens.

Tools should fail clearly when the host is not installed, the service is stopped, the user lacks permission, or the requested capability is unsupported. Do not silently fall back to a less secure execution path.

## Validation

Build each tool on its supported platform, test help and invalid arguments, and exercise service-unavailable, permission-denied, timeout, and partial-failure cases. Keep packaging and installer references synchronized. Update child READMEs when command surfaces or runtime responsibilities change.