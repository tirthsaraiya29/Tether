# Tether security documentation

## Purpose

This directory contains security-focused documentation for Tether's threat model, trust architecture, security review, and operational safeguards. It should explain what the implementation protects, where trust is established, which components enforce authorization, and how the system behaves when a dependency or security check fails.

## Core boundaries to document

- **Discovery versus identity:** mDNS and UDP discovery locate candidate hosts; they do not authenticate a device.
- **Transport versus trust:** TLS protects the control connection, while pinned identity and pairing establish which peer is trusted.
- **Pairing versus authorization:** successful pairing establishes a device relationship; capability grants and per-operation checks still govern sensitive actions.
- **Service versus desktop session:** privileged host services must cross a deliberate IPC/session boundary for interactive desktop operations.
- **Control versus data plane:** file transfer and desktop streaming have separate endpoint and authorization considerations.
- **Authentication versus recovery:** Tether must not remove the user's ordinary OS recovery path when the phone, network, daemon, or service is unavailable.

## Review expectations

Threat-model updates must reflect the actual source tree and current release behavior. Distinguish implemented controls from planned controls. Security findings should include a reproducible path, affected boundary, impact, evidence, and a proposed root-cause fix. Do not classify a theoretical concern as a confirmed vulnerability without evidence.

## Safe handling

Never commit secrets, live tokens, private key material, production logs containing personal data, or unredacted security reports. Avoid publishing operational details that would weaken a real deployment. Keep public guidance useful without exposing sensitive deployment configuration.

## Maintenance

Coordinate this material with the OSS scanner threat model, SECURITY.md, service-specific READMEs, and the implementation. After a security-sensitive change, verify that documentation describes both the intended behavior and the failure/recovery path.