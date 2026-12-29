# Tether.PanicEngine project

## Purpose

This project contains the concrete host-side implementation of Tether's panic/lockdown engine. It coordinates the supported response to an authenticated panic trigger and maintains the state needed for consistent execution and recovery.

## Security boundary

Do not accept a panic request solely because a network packet or UI claims it occurred. Validate the trusted peer, capability, session, and policy context through the normal host enforcement path. Keep trigger validation separate from the action that changes host state. Repeated, replayed, or concurrent triggers must have deterministic behavior.

## Recovery requirements

Panic behavior must not permanently strand the legitimate user. Preserve the documented recovery route and ordinary operating-system authentication. Persisted state must be protected from tampering and must survive the failure modes it is intended to recover from. Do not silently erase recovery markers during upgrade or restart.

## Validation

Build the project and test authorized/unauthorized triggers, replay, duplicate requests, partial action failure, service restart, missing desktop session, recovery, and ordinary sign-in fallback on disposable systems. Coordinate behavior with the parent panic-engine README, enforcement, and recovery projects.