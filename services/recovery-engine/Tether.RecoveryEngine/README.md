# Tether.RecoveryEngine project

## Purpose

This project implements the host-side recovery engine used by Tether's security-sensitive workflows. It coordinates recovery from interrupted or failed operations and helps restore a known, usable state without weakening the host's ordinary authentication or administrative recovery mechanisms.

## Recovery design

Recovery actions should be narrow, idempotent, and safe to retry. Validate persisted state before acting on it; a file or marker is not automatically authentic. Keep recovery separate from the operation that originally failed so that partial state can be diagnosed and repaired without repeating unsafe actions.

## Integration

The panic engine may create state that requires recovery. Communication service and platform sign-in components report relevant failures. Trust and security components supply identity and policy context. The recovery engine coordinates these components but should not take ownership of their private credentials or long-term key material.

## Validation

Test successful recovery, repeated attempts, stale/corrupt state, interrupted recovery, missing dependencies, permission denial, service restart, and recovery through ordinary OS authentication. Verify that an untrusted peer cannot invoke recovery to bypass policy. Update this README when recovery state or orchestration changes.