# Tether Linux greeter integration

## Purpose

This tool supports the Linux sign-in or unlock integration used by Tether. It sits close to the operating system's authentication path and must be treated as security-critical. A greeter component is not the authority that decides whether a phone is trusted; it participates in a carefully constrained platform flow and must preserve ordinary authentication.

## Responsibilities and boundaries

Keep the greeter's UI/prompt responsibilities separate from PAM and daemon-side verification. Any response from the phone or daemon must be validated by the trusted host-side authentication path. Do not store reusable secrets in the greeter process, logs, command-line arguments, or temporary files. Treat IPC and environment data as untrusted until validated.

The integration must handle a phone that is offline, an unavailable daemon, a network failure, a stale pairing, a user cancellation, and a failed biometric or approval step. These conditions must not remove the user's normal local password or other supported recovery route.

## Platform constraints

Linux display managers and PAM stacks vary. Do not assume one greeter, desktop, or distribution. Document the supported integration points and make unsupported environments fail clearly rather than modifying unrelated authentication configuration.

## Validation

Test on disposable Linux systems and verify both the Tether-assisted path and normal login fallback. Include service unavailable, user cancellation, wrong identity, stale trust, malformed response, PAM failure, logout, and upgrade/uninstall. Coordinate changes with services/pam-tether, Linux daemon, installer, and systemd documentation.