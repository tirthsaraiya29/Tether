# Tether test projects

## Purpose

The tests directory contains automated checks for Tether's host-side behavior, native Windows components, and Linux implementation. Tests are not optional documentation: they are the executable record of expected protocol behavior, security invariants, lifecycle guarantees, and platform compatibility.

## Test projects

- **Tether.Tests/** — managed .NET tests for shared and service-level behavior. Use this project for deterministic unit tests, protocol validation, state transitions, and logic that can be exercised without a real desktop session.
- **Tether.NativeTests/** — native tests for Windows C/C++ components such as the Credential Provider and related helpers. These tests cover native interfaces, memory/resource behavior, and platform-specific contracts that managed tests cannot adequately exercise.
- **Tether.LinuxTests/** — Linux-focused tests for daemon and platform integration behavior. Keep distro/session-specific assumptions explicit and distinguish unit coverage from tests requiring a running desktop or system service.

## Test design

Prefer tests that assert observable behavior and security outcomes rather than implementation details. Include negative cases: malformed frames, stale proofs, wrong identities, missing permissions, interrupted operations, and cleanup after failure. Tests should not depend on live credentials, real user secrets, or a developer's personal machine state.

For protocol changes, cover both valid and invalid serialization and confirm that Android, Windows, and Linux remain compatible. For privileged operations, use mocks or disposable test environments and never weaken production checks merely to make tests pass.

## Running and interpreting tests

Use the root solution and CI workflow as the source of truth for supported commands and runner requirements. Some native and desktop tests require a matching OS runner; a green Linux job does not prove Windows Credential Provider behavior, and a Windows build does not prove Wayland session integration.

Update the relevant child README when adding or moving test projects, and keep test names aligned with the behavior they protect.