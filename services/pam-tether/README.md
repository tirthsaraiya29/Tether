# Tether Linux PAM integration

## Purpose

This project integrates Tether with the Linux Pluggable Authentication Modules framework for the supported phone-assisted sign-in or unlock path. PAM executes inside a critical authentication flow. A defect can prevent users from logging in, so this component must preserve the operating system's ordinary authentication and recovery mechanisms.

## Authentication boundary

The PAM module must validate the relevant user, host, session, and trusted-device context through the supported daemon/IPC path. A reachable phone, discovery response, display name, or UI approval message is not sufficient proof. Keep the PAM module narrow: it should participate in the authentication decision and should not implement its own network protocol, trust database, or unrestricted privileged command runner.

## Failure and fallback behavior

Define behavior for phone unavailable, daemon stopped, network unavailable, stale pairing, identity mismatch, timeout, user cancellation, malformed response, and internal error. Failures must not silently become success. At the same time, the integration must not remove the user's supported local password or administrative recovery path. Preserve PAM control-flow semantics and avoid changes that accidentally make unrelated login methods mandatory.

Do not log passwords, tokens, pairing codes, private keys, or authentication proofs. Validate all data crossing process boundaries and keep timeouts bounded.

## Validation

Test on disposable Linux systems with a known-good recovery account and console access. Verify successful Tether-assisted flow, each failure mode, ordinary password login, display-manager behavior, SSH/local policy interactions where relevant, upgrade, and uninstall. Test more than one supported distribution/display manager before broadening compatibility claims.