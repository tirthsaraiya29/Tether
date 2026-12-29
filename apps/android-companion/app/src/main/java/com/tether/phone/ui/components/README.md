# Android reusable UI components

## Purpose

This package contains reusable Jetpack Compose building blocks used by Tether's Android screens. Components here are presentation primitives and composed widgets, not owners of pairing, network transport, device trust, or privileged host operations. They should render state supplied by screen/view-model layers and report user intent through explicit callbacks.

## File guide

- **`AtmosphericCanvas.kt`** — provides the app's atmospheric visual treatment. Keep drawing work efficient, deterministic, and clipped to the component's bounds; avoid putting network or lifecycle work in drawing code.
- **`IntegrityBypassWarningDialog.kt`** — presents a warning when the app is running in an integrity-bypass context. The warning must remain clear and truthful, must not imply that bypass mode has production integrity guarantees, and must not silently authorize sensitive operations.
- **`LaptopScreenCard.kt`** — reusable laptop/host summary card. It should display the host state supplied by its caller and keep unavailable, disconnected, and untrusted states distinguishable.
- **`ProfessionalComponents.kt`** — shared higher-level visual components used to keep common controls, surfaces, and interaction patterns consistent across screens. Add new shared UI here only when more than one screen genuinely benefits from the abstraction.

## Integration rules

Screens under the sibling `screens/` package compose these components into user workflows. Theme tokens come from `theme/`; app state and actions originate in the phone application layer. Keep component APIs focused on visual inputs and callbacks rather than passing entire service objects or opening sockets from composables.

Accessibility is part of the component contract: provide meaningful semantics, adequate touch targets, content descriptions where needed, and usable contrast. Do not encode critical security state through color alone. Long-running work belongs in lifecycle-aware state holders, not in composable rendering paths.

## Validation

Build both relevant Android variants after changing shared UI. Exercise loading, empty, error, disconnected, denied, and success states, and verify layout at compact and expanded screen sizes. Check accessibility labels and ensure dialogs cannot accidentally confirm an operation through stale state. Update this guide when a component is added, removed, or changes its public role.