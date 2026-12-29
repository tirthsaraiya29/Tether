# Linux host documentation

## Purpose

This directory documents the Linux-specific behavior of Tether's host implementation. The Linux daemon is a separate native integration from the Windows service: it uses Linux session, desktop, service-management, filesystem, and security facilities while preserving the shared Tether protocol and capability contract.

## What belongs here

Document supported distributions and runtime prerequisites, daemon installation and removal, systemd lifecycle, permissions, configuration, desktop-session discovery, and troubleshooting. Be explicit about whether a behavior applies to a system daemon, a logged-in user session, or both. Do not describe a feature as universally supported merely because it works on one desktop environment.

## Desktop-session distinctions

Wayland and X11 are different integration targets. Screen capture and input may require compositor portals or session-specific permissions on Wayland. A daemon launched by systemd does not automatically inherit the user's DBus session, runtime directory, or graphical environment. User logout, session switching, screen lock, and compositor restart must be considered in lifecycle documentation.

## Security and operations

Describe required privileges narrowly. Explain how trust material is stored, how the service is supervised, and how an administrator can diagnose failures without exposing private keys, pairing codes, or authentication proofs. Keep systemd unit, installer, SELinux policy, and runtime instructions aligned.

## Validation

Verify every command on a clean supported Linux installation or disposable VM. Test both successful setup and failure paths, including missing dependencies, permission denial, daemon restart, and unsupported desktop services. Link implementation details to the relevant Tether.LinuxDaemon and installer README files.