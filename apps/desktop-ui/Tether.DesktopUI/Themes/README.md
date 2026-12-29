# Windows desktop UI themes

## Purpose

This directory contains the visual theme definitions and resources used by the Tether Windows desktop application. Theme files control presentation consistency across windows, dialogs, controls, and status surfaces; they should not contain business logic or service authorization decisions.

## Design responsibilities

Keep colors, typography, spacing, control templates, and state visuals centralized so feature screens do not each invent their own styling. Use semantic resources for connected/disconnected, trusted/untrusted, warning, error, and disabled states. Security-sensitive states must remain understandable without relying on color alone.

## Integration

The desktop UI consumes host state from the communication service. Theme resources should render that state faithfully and must not imply that a request succeeded before the service confirms it. Update dialogs and progress surfaces should distinguish checking, downloading, verifying, installing, restarting, and failure states.

## Validation

Build the desktop UI and inspect the main screens, dialogs, update flow, high-DPI scaling, light/dark surfaces where supported, keyboard navigation, and accessibility contrast. Check resource key references after renaming. Update this README when new theme dictionaries or shared styling systems are introduced.