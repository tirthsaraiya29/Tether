# tetherctl command-line interface

## Purpose

tetherctl is Tether's command-line interface for supported host administration and inspection tasks. It gives operators a scriptable surface for interacting with the local Tether host without requiring the Android UI. It is a client of the host service/daemon, not a replacement for the service's authorization logic.

## Command and service boundary

Commands should map to explicit supported operations and use the documented local IPC or control interface. The service or daemon remains responsible for authenticating the caller, validating parameters, checking policy, and performing privileged actions. Never treat possession of the CLI binary as authorization.

Keep command names and output stable enough for scripts, but make failures explicit: host not installed, service stopped, permission denied, unsupported capability, invalid arguments, timeout, and operation failure should be distinguishable. Avoid placing secrets in command-line arguments or shell history.

## Output and safety

Use structured output where automation needs it and human-readable output for interactive use. Do not print private keys, pairing codes, authentication proofs, tokens, or sensitive file contents. Destructive or privileged operations should require clear target selection and confirmation where appropriate.

## Validation

Test help, invalid commands, malformed values, service unavailable, permission denied, timeout, cancellation, and partial failure. Verify that CLI output reflects the host's confirmed result rather than optimistic success. Keep command behavior synchronized with the service protocol and update this README when the command surface changes.