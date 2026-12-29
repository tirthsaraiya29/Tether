# Linux daemon test project

## Purpose

This project contains Linux-specific automated tests for Tether host behavior. It protects the Linux daemon's platform adapters, configuration, trust and session lifecycle, and integration with Linux facilities. It complements cross-platform managed tests but does not replace validation on real Wayland/X11 desktops or systemd-managed installations.

## What belongs here

Use this project for Linux-specific path handling, platform detection, daemon configuration, session discovery, systemd integration helpers, desktop capability availability, and Linux security behavior. Keep tests deterministic where possible and isolate tests that require DBus, a compositor, privileged operations, or a running daemon.

## Test environment

Tests must not depend on the developer's personal desktop session or real trust store. Use temporary directories, controlled environment variables, fake platform adapters, and disposable service configuration. Tests that need elevated privileges or an actual compositor should be clearly separated and run only on an appropriate CI runner or disposable VM.

## Validation

Run the Linux test project on Linux, then exercise integration behavior on supported desktop sessions. Include missing permissions, unavailable services, user switching, logout races, daemon restart, malformed input, and filesystem edge cases. A green unit-test result does not prove Wayland portal or real input integration works; document that distinction in test names and CI output.