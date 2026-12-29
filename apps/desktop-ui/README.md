# Tether Windows desktop UI

## Purpose

This project contains the Windows desktop user interface for Tether. It presents host state and user-facing controls while the CommunicationService owns privileged host operations and network protocol handling. The UI must remain a client of those service boundaries rather than duplicating privileged behavior inside the desktop process.

## Architecture and responsibilities

The desktop UI is responsible for rendering current connection/device state, presenting available actions, collecting user intent, and displaying confirmed results and errors. It should communicate with the host service through the supported local IPC contract. It must distinguish disconnected, untrusted, trusted, unavailable, denied, and failed states rather than reducing them to a generic connected indicator.

The UI project may contain themes, assets, update presentation, and application lifecycle code. Keep visual resources and presentation state separate from security decisions. A visible button is not authorization; the service must validate every sensitive request.

## Update integration

The Updates child directory contains UI-side update behavior and presentation. The actual installation lifecycle belongs to the updater project. Keep version checks, downloaded metadata, user confirmation, installer launch, and restart behavior coordinated with the updater and versioned-build workflow.

## Validation

Build the Windows UI with the supported .NET toolchain. Test service unavailable, IPC failure, user-session changes, stale device state, rejected capability requests, high-DPI layouts, keyboard navigation, and update failure. When changing IPC messages or shared DTOs, build and test the service and shared projects too.