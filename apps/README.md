# Tether application projects

## Purpose

The `apps/` directory contains user-facing applications and platform-specific client utilities. These are the installable or directly user-operated parts of Tether, separated from privileged host services and shared protocol contracts so each platform can use its native framework, packaging format, and lifecycle.

## Project layout

- **`android-companion/`** — Kotlin and Jetpack Compose phone application. It discovers and pairs with Tether hosts, maintains the phone-side trust relationship, presents host capabilities, and provides user interfaces for remote operations such as device management, file transfer, remote input, desktop access, and terminal interaction. Gradle source sets and build variants determine which resources and code are included in each APK.
- **`desktop-ui/`** — Windows desktop user interface. It provides the interactive desktop experience and communicates with the host-side service through the supported local IPC boundary. UI code should not silently take ownership of privileged service operations.
- **`updater/`** — Windows updater application. It handles update installation as a separate process so replacing application binaries does not depend on the running UI or service holding files open.

## Architectural boundaries

The applications communicate with the host through the documented protocol and service interfaces. Shared DTOs and event contracts live under `shared/`; host-side transport, authorization, and OS integration live under `services/`. Keep those boundaries explicit. A UI action is a request, not proof that the host operation succeeded. Display confirmed service results and surface denied, unavailable, and interrupted states distinctly.

Android build variants are not interchangeable. Normal and bypass variants have different source-set and signing implications; never move variant-only code or resources into a shared directory without reviewing the Gradle configuration and release policy.

## Change impact and validation

Moving code between projects can change dependency graphs, package identities, resource merging, permissions, IPC behavior, or installer contents. For Android changes, run the relevant Gradle assemble and unit-test tasks. For Windows UI/updater changes, build the owning .NET projects and test install, update, restart, and failure/recovery behavior. For protocol or DTO changes, validate both Android and host implementations.

Each child README is the authoritative next-level guide. Update this overview when an application is added, retired, renamed, or changes its platform responsibility.