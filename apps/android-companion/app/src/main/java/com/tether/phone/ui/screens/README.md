# Android feature screens

## Purpose

This package contains the user-facing Compose screens for Tether's phone workflows. Each screen presents a focused capability and connects user actions to application state, view models, or service-facing operations. Screens are orchestration and presentation boundaries: they should not duplicate cryptographic trust decisions or implement a second network protocol.

## Screen inventory

- **`AdvancedAudioScreen.kt`** — presents advanced audio controls and host audio-related settings or actions.
- **`ApplicationManagementScreen.kt`** — presents the host application-management workflow. Treat package/application identifiers and launch requests as untrusted input at the host boundary.
- **`FileTransferScreen.kt`** — presents transfer selection, progress, completion, and failure states. Keep cancellation and partial-transfer outcomes visible; do not imply a transfer completed before the host confirms it.
- **`MainScreens.kt`** — composes the primary app navigation and top-level host interaction surfaces.
- **`NotificationSyncScreen.kt`** — configures and displays notification synchronization. Respect Android notification-listener permissions and make permission state explicit.
- **`PermissionsScreen.kt`** — explains and requests Android permissions needed by optional features. Request only permissions tied to a user-understood capability.
- **`RemoteDesktopScreen.kt`** — presents the remote desktop viewing and interaction session, including connection and stream state.
- **`RemoteInputScreen.kt`** — presents remote input controls and their current target/session state.
- **`RemoteTerminalScreen.kt`** — presents the remote terminal interface. Keep command execution tied to an explicitly selected trusted host and preserve clear session/error feedback.
- **`WindowsAdminScreen.kt`** — presents supported Windows administration actions. The host must independently authorize each privileged request; screen visibility is not authorization.

## State and security boundaries

Screens should render authoritative state from their state holders and distinguish disconnected, connected-but-untrusted, trusted, permission-denied, and operation-failed states. Avoid optimistic UI that makes a security-sensitive action appear successful before a confirmed response. Do not persist secrets in UI state or logs. Destructive or privileged actions need clear confirmation and cancellation behavior.

## Validation

Test navigation, configuration changes, process recreation, permission revocation, host disconnects, stale sessions, and rejected operations. Build the normal and bypass variants when shared screen code changes. Coordinate changes to request/response models with the phone application and host protocol implementation, and update this README when screen responsibilities change.