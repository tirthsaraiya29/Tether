# Tether panic engine

## Purpose

The panic engine implements Tether's host-side panic/lockdown response. This subsystem is security-sensitive because it can change the availability of the host and may interact with lock state, active sessions, and recovery. Keep the trigger, authorization, action, and recovery stages explicit.

## Responsibilities

The engine should accept only supported and authenticated triggers from the correct trusted context. It must validate current state and policy before executing the configured panic response. A trigger must not be accepted solely because a network packet or UI action claims that a panic event occurred.

Keep the engine's state transitions deterministic and observable. Repeated triggers, concurrent requests, partial execution, daemon/service restart, and unavailable OS facilities must have defined behavior. Avoid destructive actions that exceed the documented feature contract.

## Recovery and safety

Panic behavior must not permanently strand the legitimate user. Preserve the documented recovery route and ordinary OS authentication. Recovery state should be protected from tampering and should not be silently erased during upgrade or restart. Report unavailable or failed actions honestly.

## Validation

Test authorized and unauthorized triggers, duplicate/replayed triggers, partial failure, interrupted execution, service restart, unavailable desktop/session, recovery, and ordinary sign-in fallback. Test on disposable systems before enabling changes on a primary host. Coordinate behavior with Android UI, enforcement, and recovery-engine documentation.