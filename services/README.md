# Tether host services and security engines

## Purpose

The `services/` tree contains the host-side processes and focused security subsystems that make Tether more than a phone UI. These components run on the computer being controlled. They accept authenticated requests, translate approved capabilities into operating-system actions, maintain host trust/session state, and provide enforcement, panic, and recovery behavior.

The service layer is security-sensitive. It may run with elevated privileges or cross the boundary between a privileged service and a logged-in desktop session. A request arriving over the network is never sufficient authorization by itself.

## Subsystems

- **`communication-service/`** — Windows communication service, Linux daemon, and Windows interactive-session helper. Owns host connectivity, discovery, pairing, protocol routing, transport, IPC, device state, and platform feature adapters.
- **`enforcement-engine/`** — evaluates and applies policy for operations that require host-side enforcement. Keep policy decisions separate from UI affordances.
- **`event-bus/`** — internal event distribution used to decouple host subsystems while preserving typed event contracts and lifecycle ownership.
- **`pam-tether/`** — Linux PAM integration for the supported sign-in/unlock path. Changes can affect login availability and must preserve ordinary authentication and recovery routes.
- **`panic-engine/`** — panic/lockdown behavior. Treat triggers, authorization, state transitions, and recovery as security-critical.
- **`recovery-engine/`** — recovery workflows and state needed to restore a usable host after an interrupted or failed security-sensitive operation.
- **`trust-engine/`** — host-side trust decisions and persistence for paired devices and their identities.

## Cross-component contracts

The communication service is the host integration point, but it should not absorb every responsibility. Shared DTOs and event types live in `shared/`. Android implements the corresponding phone-side protocol and user experience. Keep wire-format changes synchronized across Kotlin and host implementations. Keep IPC message schemas synchronized across the Windows service/helper boundary and Linux session integration.

Trust, connectivity, and authorization are separate states. Discovery does not establish trust; TLS reachability does not complete pairing; pairing does not grant every capability; and an active session does not automatically authorize every operation. Preserve these distinctions in code and documentation.

## Validation and safety

Build the affected service project, run targeted tests, and run cross-platform CI for shared contracts. Exercise malformed and oversized messages, replay, timeout, disconnect, restart, permission denial, privilege boundaries, and partial failure. For PAM, Credential Provider, panic, or recovery changes, test both the intended path and the ordinary sign-in/recovery fallback on a disposable system. Do not test login-path changes on the only machine available for recovery.

Update the child README when service ownership or dependencies change.