# Linux remote terminal

## Purpose

This package implements the Linux host side of Tether's remote terminal capability. It provides a controlled terminal session to an authenticated phone peer while preserving the Linux user's session, process, and permission boundaries. A remote terminal is an explicitly powerful capability and must not be treated as a generic side effect of pairing.

## Security and lifecycle

Create terminal sessions only after the host has validated peer trust, capability authorization, and the intended user/session context. Use a defined shell and safe process-launch API; do not interpolate untrusted command text into a shell command used to create the session. Keep input/output streaming bounded, handle encoding and terminal resize behavior, and enforce idle/session timeouts.

Terminal process trees must be cleaned up on explicit close, peer disconnect, daemon shutdown, user logout, and authorization revocation. Avoid leaking environment variables, credentials, or private paths in diagnostics. Report exit status and process errors without exposing secrets.

## Validation

Test session creation, command input/output, Unicode, terminal resize, long output, backpressure, process exit, cancellation, stale session IDs, unauthorized peer, user switch, logout, daemon restart, and child-process cleanup. Verify that one terminal session cannot attach to another user's process or survive after its authorization is revoked.