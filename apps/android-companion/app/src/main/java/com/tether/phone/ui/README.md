# Android Compose presentation layer

## Purpose

This package contains the Jetpack Compose presentation layer for the Tether phone application. It organizes reusable UI components, feature screens, and visual theme definitions. It should present application state and collect user intent without taking ownership of network sessions, cryptographic trust, or host-side authorization.

## Child packages

- **components/** — reusable cards, dialogs, canvases, and other composable building blocks shared by screens.
- **screens/** — feature-level screens for host management, file transfer, remote desktop, remote input, terminal, notifications, permissions, and administration.
- **theme/** — color, typography, and theme definitions used to keep the app's visual system consistent.

## UI architecture rules

Keep composables focused on rendering and interaction. Long-running work belongs in lifecycle-aware state holders or application services. Do not open sockets, persist private keys, or perform privileged host actions directly from a composable. A screen should display the host's confirmed result and distinguish disconnected, untrusted, denied, unsupported, and failed states.

Accessibility and responsive layout are part of the UI contract. Provide meaningful semantics and content descriptions, preserve keyboard/touch usability, and do not encode critical security state through color alone.

## Validation

Build normal and bypass variants. Test loading, empty, error, permission-denied, disconnected, and success states, including process recreation and navigation. Verify accessibility labels and compact/expanded layouts. Update child documentation when screen or component responsibilities change.